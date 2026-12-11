using System;
using System.Text;
using System.IO.Hashing;
using System.IO.Pipelines;
using System.Buffers;
using System.Buffers.Binary;

namespace TelemetryParser {
    internal static class Program {
        private static Random random = new Random();
        private static DateTime datetime = new DateTime();

        public static char RandomType()
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            return chars[random.Next(chars.Length)];
        }

        struct Frame
        {
            public UInt16 magic = 0xCAFE;
            public char type;
            public UInt16 payloadLength;
            public Int64 timestamp;
            public byte[] payload;
            public UInt32 crc32;

            public Frame() { }
            public Frame(char type, Int64 timestamp, byte[] payload)
            {
                this.type = type;
                this.payloadLength = (UInt16)payload.Length;
                this.timestamp = timestamp;
                this.payload = payload;
                this.crc32 = Crc32.HashToUInt32(payload);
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
                bw.Write(frame.type);
                bw.Write(frame.payloadLength);
                bw.Write(frame.timestamp);
                bw.Write(frame.payload);
                bw.Write(frame.crc32);
            }
        }

        static async ValueTask ReadDataAsync(PipeReader reader)
        {
            while (true)
            {
                ReadResult read = await reader.ReadAsync();
                ReadOnlySequence<byte> buffer = read.Buffer;
                if (buffer.IsEmpty && read.IsCompleted) break;
                long bufferOffset = 0;

                foreach (ReadOnlyMemory<byte> segment in buffer)
                {
                    int offset = 0;
                    ReadOnlySpan<byte> bytes = segment.Span;
                    Frame temp;

                    do
                    {
                        temp.magic = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, sizeof(UInt16))); offset += sizeof(UInt16);
                        temp.type = Encoding.UTF8.GetString(bytes.Slice(offset, sizeof(char)))[0]; offset += sizeof(char);
                        temp.payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, sizeof(UInt16))); offset += sizeof(UInt16);
                        temp.timestamp = BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(offset, sizeof(Int64))); offset += sizeof(Int64);
                        ReadOnlySpan<byte> payload = bytes.Slice(offset, temp.payloadLength); offset += temp.payloadLength;
                        temp.crc32 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, sizeof(UInt32))); offset += sizeof(UInt32);

                        UInt32 tempCrc32 = Crc32.HashToUInt32(payload);

                        if (temp.magic != 0xCAFE)
                        {
                            Console.WriteLine("Magic value mismatch!");
                        }

                        if (tempCrc32 != temp.crc32)
                        {
                            Console.WriteLine("CRC32 value mismatch!");
                        }
                    }
                    while (bytes.Length >= offset);

                    bufferOffset += offset;
                }
                reader.AdvanceTo(buffer.GetPosition(bufferOffset));
            }
        }

        static void ParseFile(string filepath)
        {
            using var stream = File.Open(filepath, FileMode.Open, FileAccess.Read);
            var pipeReader = PipeReader.Create(stream);
            var read = ReadDataAsync(pipeReader);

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

            ParseFile("TestLog.txt");
        }
    }
}
