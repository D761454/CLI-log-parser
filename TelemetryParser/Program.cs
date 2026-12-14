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
            public byte[] payload = Array.Empty<byte>();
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

        static async ValueTask<int> ReadDataAsync(PipeReader reader)
        {
            while (true)
            {
                ReadResult read = await reader.ReadAsync();
                ReadOnlySequence<byte> buffer = read.Buffer;
                if (buffer.IsEmpty && read.IsCompleted) break;

                Frame temp = new(); int readFlag = -1; int remainingBytes = 0;
                foreach (ReadOnlyMemory<byte> segment in buffer)
                {
                    int offset = 0;
                    ReadOnlySpan<byte> bytes = segment.Span;

                    do
                    {
                        if (readFlag == 0)
                        {
                            readFlag = -1;
                            temp.magic += (ushort)((char)bytes[offset++]);
                        }
                        else
                        {
                            if (bytes.Length - offset < sizeof(ushort)) // cut off
                            {
                                temp.magic = (ushort)((int)((char)bytes[offset++]) << 4);
                                readFlag = 0;
                                break;
                            }
                            else
                            {
                                temp.magic = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, sizeof(ushort))); offset += sizeof(ushort);
                            }
                        }

                        if (readFlag == 0)
                        {
                            readFlag = -1;
                            temp.type = (char)bytes[offset++];
                        }
                        else
                        {
                            if (bytes.Length - offset < 1) // cut off
                            {
                                readFlag = 1;
                                break;
                            }
                            else
                            {
                                temp.type = (char)bytes[offset++];
                            }
                        }

                        if (readFlag == 0)
                        {
                            readFlag = -1;
                            temp.payloadLength += (ushort)((char)bytes[offset++]);
                        }
                        else
                        {
                            if (bytes.Length - offset < sizeof(ushort)) // cut off
                            {
                                temp.payloadLength = (ushort)((int)((char)bytes[offset++]) << 4);
                                readFlag = 2;
                                break;
                            }
                            else
                            {
                                temp.payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, sizeof(ushort))); offset += sizeof(ushort);
                            }
                        }

                        if (readFlag == 0)
                        {
                            readFlag = -1;
                            temp.timestamp += BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(offset, remainingBytes));
                            offset += remainingBytes;
                            remainingBytes = 0;
                        }
                        else
                        {
                            if (bytes.Length - offset < sizeof(long)) // cut off
                            {
                                remainingBytes = sizeof(long) - (bytes.Length - offset);
                                temp.timestamp = (BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(offset, sizeof(long) - remainingBytes)) << remainingBytes);
                                readFlag = 3;
                                break;
                            }
                            else
                            {
                                temp.timestamp = BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(offset, sizeof(long))); offset += sizeof(long);
                            }
                        }

                        if (readFlag == 0)
                        {
                            readFlag = -1;
                            temp.payload.Concat(bytes.Slice(offset, remainingBytes).ToArray());
                            offset += remainingBytes;
                            remainingBytes = 0;
                        }
                        else
                        {
                            if (bytes.Length - offset < temp.payloadLength) // cut off
                            {
                                remainingBytes = temp.payloadLength - (bytes.Length - offset);
                                temp.payload = bytes.Slice(offset, temp.payloadLength - remainingBytes).ToArray();
                                readFlag = 4;
                                break;
                            }
                            else
                            {
                                ReadOnlySpan<byte> payload = bytes.Slice(offset, temp.payloadLength); offset += temp.payloadLength;
                                temp.payload = payload.ToArray();
                            }
                        }

                        if (readFlag == 0)
                        {
                            readFlag = -1;
                            temp.crc32 += BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, remainingBytes));
                            offset += remainingBytes;
                            remainingBytes = 0;
                        }
                        else
                        {
                            if (bytes.Length - offset < sizeof(uint)) // cut off
                            {
                                remainingBytes = sizeof(uint) - (bytes.Length - offset);
                                temp.crc32 = (BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, sizeof(uint) - remainingBytes)) << remainingBytes);
                                readFlag = 5;
                                break;
                            }
                            else
                            {
                                temp.crc32 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, sizeof(uint))); offset += sizeof(uint);
                            }
                        }

                        uint tempCrc32 = Crc32.HashToUInt32(temp.payload);

                        if (temp.magic != 0xCAFE)
                        {
                            Console.WriteLine("Magic value mismatch!");
                        }

                        if (tempCrc32 != temp.crc32)
                        {
                            Console.WriteLine("CRC32 value mismatch!");
                        }

                        
                    }
                    while (bytes.Length > offset);
                }
                reader.AdvanceTo(buffer.End);
            }
            return 0;
        }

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
