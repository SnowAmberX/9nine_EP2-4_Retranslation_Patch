using System;
using System.IO;
using System.Text;

namespace SakuraSteam
{
    internal sealed class S9Delta
    {
        const int MaximumFile = 128 * 1024 * 1024;

        internal readonly int SourceLength, FinalLength;
        internal readonly string SourceHash, FinalHash;

        S9Delta(BinaryReader reader)
        {
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "S9D1")
                throw new IOException("不支持的简中差分头。");

            SourceLength = reader.ReadInt32();
            FinalLength = reader.ReadInt32();
            if (SourceLength < 0 || FinalLength <= 0 || SourceLength > MaximumFile || FinalLength > MaximumFile)
                throw new IOException("简中差分声明了无效的文件长度。");
            SourceHash = ReadHash(reader);
            FinalHash = ReadHash(reader);
        }

        static string ReadHash(BinaryReader reader)
        {
            byte[] bytes = reader.ReadBytes(32);
            if (bytes.Length != 32) throw new EndOfStreamException("简中差分缺少完整的 SHA-256。");
            return BitConverter.ToString(bytes).Replace("-", "");
        }

        internal static S9Delta Inspect(Stream code)
        {
            using (var reader = new BinaryReader(code, Encoding.UTF8, true))
            {
                var header = new S9Delta(reader);
                header.ReadRecords(reader, null, null);
                return header;
            }
        }

        internal void CheckSource(byte[] source, string name)
        {
            using (var input = new MemoryStream(source, false))
            {
                if (input.Length != SourceLength || SafeFs.Hash(input) != SourceHash)
                    throw new IOException("原游戏文件版本与简中差分不匹配：" + name);
            }
        }

        internal void Apply(Stream code, byte[] source, Stream output, string name)
        {
            CheckSource(source, name);
            using (var reader = new BinaryReader(code, Encoding.UTF8, true))
            {
                var header = new S9Delta(reader);
                if (header.SourceLength != SourceLength || header.FinalLength != FinalLength
                    || header.SourceHash != SourceHash || header.FinalHash != FinalHash)
                    throw new IOException("简中差分在安装期间发生变化：" + name);
                ReadRecords(reader, source, output);
            }
        }

        void ReadRecords(BinaryReader reader, byte[] source, Stream output)
        {
            int written = 0;
            var buffer = new byte[8192];
            while (true)
            {
                int count = reader.ReadInt32();
                if (count == 0)
                {
                    if (written != FinalLength || reader.BaseStream.ReadByte() != -1)
                        throw new IOException("简中差分长度不符，或结束记录之后仍有内容。");
                    return;
                }

                long amount = Math.Abs((long)count);
                if (amount > FinalLength - written)
                    throw new IOException("简中差分指令超出目标文件范围。");

                if (count > 0)
                {
                    int offset = reader.ReadInt32();
                    if (offset < 0 || offset > SourceLength || count > SourceLength - offset)
                        throw new IOException("简中差分的复制指令超出原文件范围。");
                    if (output != null) output.Write(source, offset, count);
                }
                else
                {
                    int remaining = (int)amount;
                    while (remaining > 0)
                    {
                        int chunk = reader.Read(buffer, 0, Math.Min(remaining, buffer.Length));
                        if (chunk == 0) throw new EndOfStreamException("简中差分字面量被截断。");
                        if (output != null) output.Write(buffer, 0, chunk);
                        remaining -= chunk;
                    }
                }
                written += (int)amount;
            }
        }
    }
}
