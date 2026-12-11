using System;
using System.Text;
using System.IO.Hashing;
using System.IO.Pipelines;
using System.Buffers;
using System.Buffers.Binary;

namespace TelemetryParser {
    internal static class Program {
        private static readonly Random random = new();
        private static DateTime datetime = new();

        public static char RandomType()
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            return chars[random.Next(chars.Length)];
        }

        struct Frame
        {
            public ushort magic = 0xCAFE;
            public char type;
            public ushort payloadLength;
            public long timestamp;
            public byte[] payload;
            public uint crc32;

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

                ReadOnlySpan<byte> splitSegment = default;

                foreach (ReadOnlyMemory<byte> segment in buffer)
                {
                    int offset = 0;
                    ReadOnlySpan<byte> bytes = segment.Span;
                    Frame temp;

                    do
                    {
                        if (splitSegment.IsEmpty)
                        {
                            temp.magic = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, sizeof(ushort))); offset += sizeof(ushort);
                            temp.type = (char)bytes[offset++];
                            temp.payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, sizeof(ushort))); offset += sizeof(ushort);
                            temp.timestamp = BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(offset, sizeof(long))); offset += sizeof(long);
                            ReadOnlySpan<byte> payload = bytes.Slice(offset, temp.payloadLength); offset += temp.payloadLength;
                            temp.crc32 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, sizeof(uint))); offset += sizeof(uint);

                            uint tempCrc32 = Crc32.HashToUInt32(payload);

                            if (temp.magic != 0xCAFE)
                            {
                                Console.WriteLine("Magic value mismatch!");
                            }

                            if (tempCrc32 != temp.crc32)
                            {
                                Console.WriteLine("CRC32 value mismatch!");
                            }
                        }
                        else
                        {

                        }

                        
                    }
                    while (bytes.Length > offset);
                }
                reader.AdvanceTo(buffer.End);
            }
            return 0;
        }

        static async ValueTask<int> ParseFile(string filepath)
        {
            await using var stream = File.Open(filepath, FileMode.Open, FileAccess.Read);
            var pipeReader = PipeReader.Create(stream);
            var read = await ReadDataAsync(pipeReader);
            return read;
        }

        static void Main(string[] args) {
            Console.WriteLine("Hello, World!");

            // [Magic: 2 bytes (0xCAFE)]
            // [RecordType: 1 byte]
            // [PayloadLength: 2 bytes (uint16 LE)]
            // [TimestampTicks: 8 bytes (int64 LE)]
            // [Payload: N bytes]
            // [CRC32: 4 bytes (uint32 LE)]

            // crc 32 based on payload
            // should include errored magic and crc32s to handle error recovery

            GenerateFile("TestLog.txt");
            _ = ParseFile("TestLog.txt");
        }
    }
}
