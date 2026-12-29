using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SakuraSteam
{
    internal static class SafeFs
    {
        const uint Read = 0x80000000, Delete = 0x10000, ReadAttributes = 0x80;
        const uint OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const int RenameInfo = 3, DispositionInfo = 4, StreamInfo = 7;

        [StructLayout(LayoutKind.Sequential)]
        struct Information
        {
            public FileAttributes Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
            IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information information);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, IntPtr data, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, IntPtr data, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateDirectory(string path, IntPtr security);

        static IOException OsError(string operation, string path)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            return new IOException(operation + "失败（" + error.Message + "）\n" + path, error);
        }

        static SafeFileHandle Open(string path, bool directory, uint access, FileShare share)
        {
            var handle = CreateFile(path, access, share, IntPtr.Zero, OpenExisting,
                OpenReparsePoint | (directory ? BackupSemantics : 0), IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = OsError("安全打开", path);
                handle.Dispose();
                throw error;
            }

            try
            {
                Information info;
                if (!GetFileInformationByHandle(handle, out info)) throw OsError("读取文件属性", path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("拒绝符号链接、目录联接或其他重解析路径。\n" + path);
                if (directory != ((info.Attributes & FileAttributes.Directory) != 0))
                    throw new IOException("文件与目录类型冲突。\n" + path);
                if (!directory && info.Links != 1)
                    throw new IOException("拒绝带硬链接的文件。\n" + path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        internal static SafeFileHandle PinDirectory(string path)
        {
            return Open(path, true, ReadAttributes, FileShare.Read | FileShare.Write);
        }

        internal static SafeFileHandle PinMovableDirectory(string path)
        {
            return Open(path, true, ReadAttributes | Delete, FileShare.Read | FileShare.Write);
        }

        internal sealed class PinnedPath : IDisposable
        {
            readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();

            internal PinnedPath(string path)
            {
                var parents = new Stack<string>();
                for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
                    parents.Push(current.FullName);
                try
                {
                    foreach (var parent in parents) handles.Add(PinDirectory(parent));
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                for (var index = handles.Count - 1; index >= 0; index--) handles[index].Dispose();
                handles.Clear();
            }
        }

        internal static void NewDirectory(string path)
        {
            if (!CreateDirectory(path, IntPtr.Zero)) throw OsError("新建专用目录", path);
        }

        internal static bool Exists(string path)
        {
            try
            {
                File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static FileStream ReadFile(string path)
        {
            var handle = Open(path, false, Read, FileShare.Read);
            try { return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }

        internal static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal static string HashFile(string path, long expectedLength)
        {
            using (var file = ReadFile(path))
            {
                if (file.Length != expectedLength)
                    throw new IOException("文件大小与安装清单不符。\n" + path);
                RequireNoNamedStreams(file.SafeFileHandle, path);
                return Hash(file);
            }
        }

        internal static void RequireNoNamedStreams(SafeFileHandle handle, string path)
        {
            const int headerSize = 24;
            const int noStreams = 38, bufferTooSmall = 122, moreData = 234;
            for (int size = 1024; size <= 1024 * 1024; size *= 2)
            {
                IntPtr data = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetFileInformationByHandleEx(handle, StreamInfo, data, (uint)size))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == noStreams) return;
                        if (error == bufferTooSmall || error == moreData) continue;
                        throw OsError("检查命名数据流", path);
                    }

                    for (int offset = 0; offset <= size - headerSize;)
                    {
                        int next = Marshal.ReadInt32(data, offset);
                        int length = Marshal.ReadInt32(data, offset + sizeof(int));
                        if (length < 0 || length % sizeof(char) != 0 || length > size - offset - headerSize)
                            break;

                        string name = Marshal.PtrToStringUni(IntPtr.Add(data, offset + headerSize), length / sizeof(char));
                        if (length != 0 && !String.Equals(name, "::$DATA", StringComparison.Ordinal))
                            throw new IOException("检测到命名数据流，已保留该文件或目录。\n" + path);
                        if (next == 0) return;
                        if (next < headerSize + length || next > size - offset - headerSize)
                            break;
                        offset += next;
                    }

                    throw new IOException("无法核对命名数据流信息。\n" + path);
                }
                finally { Marshal.FreeHGlobal(data); }
            }
            throw new IOException("命名数据流信息超出核对范围。\n" + path);
        }

        internal static void Move(SafeFileHandle source, string destination)
        {
            byte[] encoded = Encoding.Unicode.GetBytes(destination);
            int lengthOffset = IntPtr.Size * 2;
            int nameOffset = lengthOffset + sizeof(int);
            int size = nameOffset + encoded.Length + sizeof(char);

            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(data, i, 0);
                Marshal.WriteInt32(data, lengthOffset, encoded.Length);
                Marshal.Copy(encoded, 0, IntPtr.Add(data, nameOffset), encoded.Length);
                if (!SetFileInformationByHandle(source, RenameInfo, data, (uint)size))
                    throw OsError("原子移动", destination);
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        internal static void MarkForDeletion(SafeFileHandle handle, string path)
        {
            RequireNoNamedStreams(handle, path);
            IntPtr argument = Marshal.AllocHGlobal(1);
            try
            {
                Marshal.WriteByte(argument, 0, 1);
                if (!SetFileInformationByHandle(handle, DispositionInfo, argument, 1))
                    throw OsError("删除已验证的文件或空目录", path);
            }
            finally { Marshal.FreeHGlobal(argument); }
        }

        internal static SafeFileHandle PinExactFileForDeletion(string path, long length, string hash)
        {
            var handle = Open(path, false, Read | Delete, FileShare.Read);
            try
            {
                RequireNoNamedStreams(handle, path);
                var readOnlyView = new SafeFileHandle(handle.DangerousGetHandle(), false);
                using (var stream = new FileStream(readOnlyView, FileAccess.Read))
                    if (stream.Length != length || !String.Equals(Hash(stream), hash, StringComparison.Ordinal))
                        throw new IOException("文件与安装清单不符，已停止恢复。\n" + path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
    }
}
