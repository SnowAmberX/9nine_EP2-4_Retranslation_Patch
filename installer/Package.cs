using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SakuraSteam
{
    internal sealed class Episode
    {
        internal readonly int Number, ScriptCount;
        internal readonly string AppId, BuildId, Title, ExeName, Sample;
        internal readonly char ScriptPrefix;

        internal Episode(int number, string appId, string buildId, string title, string exeName,
            int scriptCount, char prefix, string sample)
        {
            Number = number;
            AppId = appId;
            BuildId = buildId;
            Title = title;
            ExeName = exeName;
            ScriptCount = scriptCount;
            ScriptPrefix = prefix;
            Sample = sample;
        }

        internal string SteamFolder { get { return "9-nine-Episode " + Number; } }
        internal string ResourceName { get { return Number + ".zip"; } }

        internal static readonly Episode[] Known = {
            new Episode(2, "1033420", "4060168", "9-nine- 天色天歌天籁音", "nine_sorairo.exe", 36, 'b', "b01.txt.scn"),
            new Episode(3, "1142830", "5514870", "9-nine- 春色春恋春熙风", "nine_haruiro.exe", 48, 'c', "c01a.txt.scn"),
            new Episode(4, "1424660", "6412439", "9-nine- 雪色雪花雪之痕", "nine_yukiiro.exe", 52, 'd', "d01.txt.scn")
        };
    }

    internal static class Steam
    {
        internal static string Locate(Episode episode)
        {
            const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App ";
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(uninstall + episode.AppId, false))
                return key == null ? null : key.GetValue("InstallLocation") as string;
        }

        internal static bool IsRunning(Episode episode)
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(episode.ExeName));
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }

        internal static string Normalize(Episode episode, string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) throw new IOException("Steam 未登记本作安装位置。");
            if (raw.Length < 3 || raw[1] != ':' || raw[2] != '\\' || !Char.IsLetter(raw[0]))
                throw new IOException("只支持本地 Steam 游戏库的绝对路径。");
            string path = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar);
            var folder = new DirectoryInfo(path);
            if (!String.Equals(folder.Name, episode.SteamFolder, StringComparison.OrdinalIgnoreCase)
                || folder.Parent == null || folder.Parent.Parent == null
                || !String.Equals(folder.Parent.Name, "common", StringComparison.OrdinalIgnoreCase)
                || !String.Equals(folder.Parent.Parent.Name, "steamapps", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Steam 路径与本作的安装目录不匹配。");
            return path;
        }

        static string ManifestValue(string manifest, string key)
        {
            var matches = Regex.Matches(manifest, "^\\s*\"" + key + "\"\\s+\"([^\"\\r\\n]*)\"[ \\t]*\\r?$",
                RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (matches.Count != 1) throw new IOException("Steam 安装清单字段缺失或重复：" + key);
            return matches[0].Groups[1].Value;
        }

        internal static string Check(Episode episode, string path)
        {
            foreach (string name in new[] { episode.ExeName, "data.xp3", "steam.xp3" })
                using (var file = SafeFs.ReadFile(Path.Combine(path, name)))
                    if (file.Length == 0) throw new IOException("安装文件为空：" + name);

            string steamApps = Directory.GetParent(path).Parent.FullName;
            string manifest = Path.Combine(steamApps, "appmanifest_" + episode.AppId + ".acf");
            using (var file = SafeFs.ReadFile(manifest))
            using (var reader = new StreamReader(file, Encoding.UTF8, true))
            {
                if (file.Length > 1024 * 1024) throw new IOException("Steam 安装清单异常过大。");
                string contents = reader.ReadToEnd();
                if (ManifestValue(contents, "appid") != episode.AppId
                    || !String.Equals(ManifestValue(contents, "installdir"), episode.SteamFolder, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Steam 安装清单不属于本作。");
                return ManifestValue(contents, "buildid");
            }
        }
    }

    internal sealed class Package : IDisposable
    {
        internal const string OwnerFile = ".sakura-steam.manifest";
        static readonly StringComparer SamePath = StringComparer.OrdinalIgnoreCase;
        static readonly Regex Reserved = new Regex(@"^(CON|PRN|AUX|NUL|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        readonly ZipArchive zip;

        internal sealed class FileRecord
        {
            internal string Relative, Hash;
            internal long Length;
            internal ZipArchiveEntry Entry;
            internal S9Delta Delta;
            internal string Original;
        }

        internal readonly Dictionary<string, FileRecord> Files = new Dictionary<string, FileRecord>(SamePath);
        internal readonly HashSet<string> Directories = new HashSet<string>(SamePath);
        readonly byte[] marker;

        internal IEnumerable<FileRecord> Deltas { get { return Files.Values.Where(record => record.Delta != null); } }

        internal Package(Episode episode, Stream archive)
        {
            if (archive == null) throw new IOException("安装器缺少本作的内嵌资源。");
            try { zip = new ZipArchive(archive, ZipArchiveMode.Read, false, Encoding.UTF8); }
            catch { archive.Dispose(); throw; }

            try
            {
                long size = 0;
                var entryNames = new HashSet<string>(SamePath);
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
                    string name = NormalizeName(directory ? entry.FullName.Substring(0, entry.FullName.Length - 1) : entry.FullName);
                    if (!entryNames.Add(name) || SamePath.Equals(name, OwnerFile))
                        throw new IOException("内嵌资源路径重复或占用了安装标记。");
                    if (directory)
                    {
                        if (entry.Length != 0) throw new IOException("内嵌资源目录含异常内容。");
                        Directories.Add(name);
                        AddAncestors(name);
                        continue;
                    }
                    size += entry.Length;
                    if (size > 160L * 1024 * 1024 || entry.Length > 20L * 1024 * 1024 || Files.Count >= 2048)
                        throw new IOException("内嵌资源超过大小限制。");
                    var record = new FileRecord { Relative = name, Length = entry.Length, Entry = entry };
                    using (var source = entry.Open())
                    {
                        if (name.EndsWith(".s9", StringComparison.OrdinalIgnoreCase))
                        {
                            record.Relative = NormalizeName(entry.FullName.Substring(0, entry.FullName.Length - 3));
                            record.Original = OriginalName(episode, record.Relative);
                            record.Delta = S9Delta.Inspect(source);
                            record.Length = record.Delta.FinalLength;
                            record.Hash = record.Delta.FinalHash;
                        }
                        else
                        {
                            record.Hash = SafeFs.Hash(source);
                        }
                    }
                    if (Files.ContainsKey(record.Relative) || SamePath.Equals(record.Relative, OwnerFile))
                        throw new IOException("内嵌资源的安装目标重复：" + record.Relative);
                    AddAncestors(record.Relative);
                    Files.Add(record.Relative, record);
                }
                if (Deltas.Select(record => record.Original).Distinct(SamePath).Count() != Deltas.Count()
                    || Deltas.Sum(record => (long)record.Delta.SourceLength) > 256L * 1024 * 1024
                    || Files.Values.Sum(record => record.Length) > 256L * 1024 * 1024)
                    throw new IOException("简中差分包含重复的原文件或超出总大小限制。");
                if (Directories.Any(Files.ContainsKey))
                    throw new IOException("内嵌资源的文件和目录重名。");

                var scn = Files.Keys.Where(name => name.StartsWith(@"_patch\scn\", StringComparison.OrdinalIgnoreCase)).ToList();
                RequireAsset("envscript.tjs");
                RequireAsset(@"_patch\scn\" + episode.Sample);
                if (scn.Count != episode.ScriptCount || scn.Any(name => !IsScript(name, episode.ScriptPrefix)))
                    throw new IOException("内嵌剧本的部数或数量与所选游戏不符。");

                var text = new StringBuilder("sakura-steam-v1\n");
                text.Append(episode.AppId).Append('\n').Append(episode.BuildId).Append('\n');
                foreach (var item in Directories.OrderBy(value => value, StringComparer.Ordinal))
                    text.Append("D\t").Append(item).Append('\n');
                foreach (var record in Files.Values.OrderBy(item => item.Relative, StringComparer.Ordinal))
                    text.Append("F\t").Append(record.Relative).Append('\t')
                        .Append(record.Length.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(record.Hash).Append('\n');
                marker = Utf8.GetBytes(text.ToString());
                using (var input = new MemoryStream(marker))
                    Files.Add(OwnerFile, new FileRecord { Relative = OwnerFile, Length = marker.Length, Hash = SafeFs.Hash(input) });
            }
            catch
            {
                zip.Dispose();
                throw;
            }
        }

        static string OriginalName(Episode episode, string target)
        {
            if (IsScript(target, episode.ScriptPrefix)) return Path.GetFileName(target);
            switch (target)
            {
                case @"_patch\main\syslangtext_sc.ini": return "syslangtext_cn.ini";
                case @"_patch\main\help_conf_sc.txt": return "help_conf_cn.txt";
                case @"_patch\main\help_exch_sc.txt": return "help_exch_cn.txt";
                default: throw new IOException("内嵌差分不在本作允许导出的文件清单中：" + target);
            }
        }

        internal Dictionary<string, byte[]> ReadOriginals(string root)
        {
            using (new SafeFs.PinnedPath(root)) return ReadPinnedOriginals(root);
        }

        internal Dictionary<string, byte[]> ReadPinnedOriginals(string root, Dictionary<string, string> exported = null)
        {
            var originals = new Dictionary<string, byte[]>(SamePath);
            foreach (var record in Deltas)
            {
                string path = Path.Combine(root, exported == null ? record.Original : exported[record.Original]);
                using (var file = SafeFs.ReadFile(path))
                {
                    SafeFs.RequireNoNamedStreams(file.SafeFileHandle, path);
                    if (file.Length != record.Delta.SourceLength)
                        throw new IOException("原游戏文件的大小与简中差分不匹配：" + record.Original);
                    var data = new byte[record.Delta.SourceLength];
                    int offset = 0;
                    while (offset < data.Length)
                    {
                        int count = file.Read(data, offset, data.Length - offset);
                        if (count == 0) throw new EndOfStreamException("原游戏文件提前结束：" + record.Original);
                        offset += count;
                    }
                    record.Delta.CheckSource(data, record.Original);
                    originals.Add(record.Original, data);
                }
            }
            return originals;
        }

        internal void CheckReconstruction(Dictionary<string, byte[]> originals)
        {
            foreach (var record in Deltas)
            {
                byte[] original = RequireOriginal(record, originals);
                using (var sha = SHA256.Create())
                using (var input = record.Entry.Open())
                using (var hashing = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
                {
                    record.Delta.Apply(input, original, hashing, record.Original);
                    hashing.FlushFinalBlock();
                    if (BitConverter.ToString(sha.Hash).Replace("-", "") != record.Hash)
                        throw new IOException("简中差分的目标文件哈希不符：" + record.Relative);
                }
            }
        }

        static byte[] RequireOriginal(FileRecord record, Dictionary<string, byte[]> originals)
        {
            byte[] original;
            if (originals == null || !originals.TryGetValue(record.Original, out original))
                throw new IOException("缺少应用简中差分所需的原文件：" + record.Original);
            return original;
        }
        static string NormalizeName(string name)
        {
            if (String.IsNullOrEmpty(name) || name.IndexOf('\\') >= 0 || name.Length > 180)
                throw new IOException("内嵌资源含无效相对路径。");
            var parts = name.Split('/');
            foreach (var component in parts)
                if (component.Length == 0 || component == "." || component == ".." || component.EndsWith(".")
                    || component.EndsWith(" ") || component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || component.Any(Char.IsControl) || Reserved.IsMatch(component))
                    throw new IOException("内嵌资源含无效路径片段。");
            return String.Join("\\", parts);
        }

        void RequireAsset(string name)
        {
            FileRecord asset;
            if (!Files.TryGetValue(name, out asset) || asset.Length < 1)
                throw new IOException("内嵌资源缺少必要文件：" + name);
        }

        static bool IsScript(string name, char prefix)
        {
            return Regex.IsMatch(name, @"^_patch\\scn\\" + prefix + @"[A-Za-z0-9_-]*\.txt\.scn$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        void AddAncestors(string name)
        {
            for (var parent = Path.GetDirectoryName(name); !String.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                Directories.Add(parent);
        }

        internal void Stage(string root, Dictionary<string, byte[]> originals)
        {
            foreach (var folder in Directories.OrderBy(name => name.Length))
            {
                string path = Path.Combine(root, folder);
                using (new SafeFs.PinnedPath(Path.GetDirectoryName(path))) SafeFs.NewDirectory(path);
            }

            foreach (var record in Files.Values)
            {
                string path = Path.Combine(root, record.Relative);
                using (new SafeFs.PinnedPath(Path.GetDirectoryName(path)))
                using (var input = record.Entry == null ? (Stream)new MemoryStream(marker) : record.Entry.Open())
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (record.Delta == null)
                    {
                        input.CopyTo(output);
                    }
                    else
                    {
                        record.Delta.Apply(input, RequireOriginal(record, originals), output, record.Original);
                    }
                    output.Flush(true);
                }
            }
        }

        public void Dispose() { zip.Dispose(); }
    }
}
