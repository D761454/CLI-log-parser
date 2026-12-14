using System;
using System.Text;
using System.IO.Hashing;
using System.IO.Pipelines;
using System.Buffers;
using System.Buffers.Binary;

// goal is to do with no heap allocations

namespace TelemetryParser {
    internal static class Program {
        private static readonly Random random = new();
        private static DateTime datetime = new();

        private static long recordsRead;
        private static long magicErrors;
        private static long crcErrors;
        private static readonly uint[] Crc32Table = CreateCrc32Table();

        public static char RandomType()
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            return chars[random.Next(chars.Length)];
        }

        struct Frame
        {
            public ushort magic = 0xCAFE;
            public char type = 'A';
            public ushort payloadLength = 0;
            public long timestamp = 0;
            public byte[] payload = [];
            public uint crc32 = 0;
            public Frame() { }
            public Frame(char type, long timestamp, byte[] payload)
            {
                this.type = type;
                this.payloadLength = (ushort)payload.Length;
                this.timestamp = timestamp;
                this.payload = payload;
                this.crc32 = Crc32.HashToUInt32(payload);

                // small error chance
                if (random.Next(100) < 1)
                {
                    this.crc32++;
                }
                if (random.Next(100) < 1)
                {
                    this.magic++;
                }
            }
        }

        /// <summary>
        /// This is a helper funtion for generating the log file for me to then parse and test the cli parser against
        /// </summary>
        /// <param name="filepath"></param>
        static void GenerateFile(string filepath)
        {
            using var stream = File.Open(filepath, FileMode.Create);
            using BinaryWriter bw = new(stream, Encoding.UTF8, false);
            for (int i = 0; i < 450000; ++i)
            {
                byte[] ba = new byte[random.Next(200)];
                random.NextBytes(ba);
                Frame frame = new(RandomType(), datetime.Ticks, ba);
                datetime = datetime.AddTicks(3);

                bw.Write(frame.magic);
                bw.Write((byte)frame.type);
                bw.Write(frame.payloadLength);
                bw.Write(frame.timestamp);
                bw.Write(frame.payload);
                bw.Write(frame.crc32);
            }
        }

        private static uint[] CreateCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint value = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB88320u : value >> 1;
                }
                table[i] = value;
            }
            return table;
        }

        /// <summary>
        /// Calculates a crc32 value from a sequence rather than a span, allowing split payloads to have correct crc32 calulcation on parsing
        /// </summary>
        /// <param name="payload"></param>
        /// <returns></returns>
        private static uint ComputeCrc32(in ReadOnlySequence<byte> payload)
        {
            uint crc = uint.MaxValue;
            foreach (ReadOnlyMemory<byte> segment in payload)
            {
                ReadOnlySpan<byte> bytes = segment.Span;
                for (int i = 0; i < bytes.Length; i++)
                {
                    crc = Crc32Table[(crc ^ bytes[i]) & 0xFF] ^ (crc >> 8);
                }
            }
            return ~crc;
        }

        /// <summary>
        /// Advance over complete frames within the buffer, leaving partial frames for subsequent calls.
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="consumed"></param>
        /// <param name="parsed"></param>
        /// <param name="badMagic"></param>
        /// <param name="badCrc"></param>
        /// <returns></returns>
        private static bool TryParseFrames(
            in ReadOnlySequence<byte> buffer,
            out SequencePosition consumed,
            ref long parsed,
            ref long badMagic,
            ref long badCrc)
        {
            var sequenceReader = new SequenceReader<byte>(buffer); // allows reading across boundaries
            consumed = buffer.Start;

            while (sequenceReader.Remaining >= sizeof(ushort) + sizeof(byte) + sizeof(ushort) + sizeof(long)) // if enough left for header
            {
                if (!sequenceReader.TryReadLittleEndian(out short rawMagic) ||
                    !sequenceReader.TryRead(out byte type) ||
                    !sequenceReader.TryReadLittleEndian(out short rawPayloadLength) ||
                    !sequenceReader.TryReadLittleEndian(out long timestamp))
                {
                    break;
                }

                ushort payloadLength = unchecked((ushort)rawPayloadLength);
                if (sequenceReader.Remaining < payloadLength + sizeof(uint)) // if not holding payload + crc32, hold off
                {
                    break;
                }

                ReadOnlySequence<byte> payload = buffer.Slice(sequenceReader.Position, payloadLength);
                sequenceReader.Advance(payloadLength);
                sequenceReader.TryReadLittleEndian(out int rawCrc);

                if (unchecked((ushort)rawMagic) != 0xCAFE)
                {
                    badMagic++;
                }
                if (ComputeCrc32(payload) != unchecked((uint)rawCrc))
                {
                    badCrc++;
                }

                _ = type;
                _ = timestamp;
                parsed++;
                consumed = sequenceReader.Position;
            }

            return consumed.Equals(buffer.End); // returns false if trailing frame
        }

        /// <summary>
        /// Repeatedly gets available bytes from the pipe and passes them to TryParseFrames
        /// </summary>
        /// <param name="reader"></param>
        /// <returns></returns>
        /// <exception cref="InvalidDataException"></exception>
        private static async ValueTask ReadDataAsync(PipeReader reader)
        {
            while (true)
            {
                ReadResult read = await reader.ReadAsync();
                ReadOnlySequence<byte> buffer = read.Buffer;
                bool fullyConsumed = TryParseFrames(buffer, out SequencePosition consumed, ref recordsRead, ref magicErrors, ref crcErrors);

                if (read.IsCompleted)
                {
                    reader.AdvanceTo(consumed, buffer.End);
                    if (!fullyConsumed)
                    {
                        throw new InvalidDataException("The input ends with an incomplete frame.");
                    }
                    break;
                }

                reader.AdvanceTo(consumed, buffer.End);

                // if a read is incomplete, its bytes are included in the next read
            }
        }

        /// <summary>
        /// Opens up a file, wrapping it within a pipe reader and asynchronously reads its data.
        /// </summary>
        /// <param name="filepath"></param>
        /// <returns></returns>
        private static async Task ParseFileAsync(string filepath)
        {
            await using var stream = new FileStream(
                filepath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);
            PipeReader pipeReader = PipeReader.Create(stream, new StreamPipeReaderOptions(
                bufferSize: 64 * 1024,
                minimumReadSize: 16 * 1024,
                leaveOpen: true));

            // try/finally ensures completeasync is awaited even on throw
            try
            {
                await ReadDataAsync(pipeReader);
            }
            finally
            {
                await pipeReader.CompleteAsync();
            }
        }

        private static async Task<int> Main(string[] args)
        {
            // [Magic: 2 bytes (0xCAFE)] [RecordType: 1 byte] [PayloadLength: 2 bytes (uint16 LE)]
            // [TimestampTicks: 8 bytes (int64 LE)] [Payload: N bytes] [CRC32: 4 bytes (uint32 LE)]
            string filepath = args.Length > 0 ? args[0] : "TestLog.txt";
            //if (args.Length == 0)
            //{
            //    GenerateFile(filepath);
            //}

            await ParseFileAsync(filepath);
            Console.WriteLine($"Records parsed: {recordsRead}; bad magic: {magicErrors}; bad CRC32: {crcErrors}");
            return magicErrors == 0 && crcErrors == 0 ? 0 : 1;
        }
    }
}
