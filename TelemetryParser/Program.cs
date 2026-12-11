using System;
using System.IO.Hashing;
using System.Timers;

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
            using FileStream stream = File.OpenWrite(filepath);
            using BinaryWriter bw = new(stream);
            for (int i = 0; i < 1000000; ++i)
            {
                byte[] ba = new byte[random.Next(200)];
                random.NextBytes(ba);
                Frame frame = new(RandomType(), datetime.Ticks, ba);
                datetime = datetime.AddTicks(3);

                bw.
            }
        }

        static void ParseFile(string filepath)
        {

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
        }
    }
}
