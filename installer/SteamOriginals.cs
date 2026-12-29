using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SakuraSteam
{
    internal static class SteamOriginals
    {
        const string EntryName = "envscript.tjs";

        internal static Dictionary<string, byte[]> Load(Episode episode, string game, Package package)
        {
            return Export(episode, game, package, StartSteam, Steam.IsRunning, TimeSpan.FromMinutes(3));
        }

        static void StartSteam(Episode episode, string game)
        {
            var start = new ProcessStartInfo("steam://rungameid/" + episode.AppId) {
                UseShellExecute = true,
                WorkingDirectory = game
            };
            using (Process.Start(start)) { }
        }

        internal static Dictionary<string, byte[]> Export(Episode episode, string game, Package package,
            Action<Episode, string> launch, Func<Episode, bool> running, TimeSpan timeout)
        {
            string token = Guid.NewGuid().ToString("N").Substring(0, 8);
            string armName = "s9-export-" + token + ".armed";
            string usedName = Path.ChangeExtension(armName, ".used");
            var exported = package.Deltas.Select((record, index) =>
                new KeyValuePair<string, string>(record.Original, "local-" + index + ".test"))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
            byte[] script = GenerateEntry(exported, armName, usedName);
            byte[] arm = Encoding.ASCII.GetBytes(token);
            var marker = Fingerprint(arm);
            var expected = new Dictionary<string, Package.FileRecord>(StringComparer.OrdinalIgnoreCase) {
                { EntryName, Fingerprint(script) },
                { armName, marker },
                { usedName, marker }
            };
            foreach (var record in package.Deltas)
                expected.Add(exported[record.Original], new Package.FileRecord {
                    Length = record.Delta.SourceLength, Hash = record.Delta.SourceHash
                });

            string video = Path.Combine(game, "video");
            string temporary = Path.Combine(game, ".s9-stage-" + Guid.NewGuid().ToString("N").Substring(0, 16));
            SafeFs.NewDirectory(temporary);
            using (var directory = SafeFs.PinMovableDirectory(temporary))
            {
                string owned = temporary;
                bool launched = false;
                try
                {
                    WriteNew(Path.Combine(temporary, EntryName), script);
                    WriteNew(Path.Combine(temporary, armName), arm);
                    if (running(episode)) throw new IOException("游戏正在运行，请先退出。");
                    if (SafeFs.Exists(video)) throw new IOException("游戏目录已出现 video，未启用临时导出。");
                    SafeFs.Move(directory, video);
                    owned = video;
                    launched = true;
                    launch(episode, game);
                    WaitForExport(episode, video, exported, usedName, running, timeout);
                    if (SafeFs.HashFile(Path.Combine(video, usedName), marker.Length) != marker.Hash)
                        throw new IOException("临时导出消费标记与本次启动不符。");
                    var originals = package.ReadPinnedOriginals(video, exported);
                    if (running(episode))
                        throw new IOException("游戏仍在运行，已停止应用简中差分。");
                    RemoveOwnedExport(directory, video, armName, expected, true);
                    return originals;
                }
                catch (Exception failure)
                {
                    // Disable the temporary entry even if Steam is still waiting for a launch.
                    bool disarmed = TryDisarm(owned, armName, expected[armName]);
                    if (!launched || !running(episode))
                    {
                        try
                        {
                            RemoveOwnedExport(directory, owned, armName, expected, false);
                        }
                        catch (IOException)
                        {
                            throw RetainedExport(owned, disarmed, failure);
                        }
                        catch (UnauthorizedAccessException)
                        {
                            throw RetainedExport(owned, disarmed, failure);
                        }
                        throw;
                    }
                    throw RetainedExport(owned, disarmed, failure);
                }
            }
        }

        static IOException RetainedExport(string path, bool disarmed, Exception reason)
        {
            return new IOException(reason.Message + "\n临时导出目录已保留：" + path
                + (disarmed ? "\n自动导出已停用。" : "\n无法验证和移除临时启动标记，请先核对目录。"), reason);
        }
        static bool TryDisarm(string root, string armName, Package.FileRecord arm)
        {
            string path = Path.Combine(root, armName);
            try
            {
                if (!SafeFs.Exists(path)) return true;
                using (var handle = SafeFs.PinExactFileForDeletion(path, arm.Length, arm.Hash))
                    SafeFs.MarkForDeletion(handle, path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static void WaitForExport(Episode episode, string video, Dictionary<string, string> exported, string usedName, Func<Episode, bool> running, TimeSpan timeout)
        {
            var duration = Stopwatch.StartNew();
            bool seenRunning = false;
            while (duration.Elapsed < timeout)
            {
                if (running(episode))
                {
                    seenRunning = true;
                }
                else
                {
                    string missing = exported.Keys.FirstOrDefault(name => !SafeFs.Exists(Path.Combine(video, exported[name])));
                    if (missing == null)
                    {
                        if (SafeFs.Exists(Path.Combine(video, usedName))) return;
                        if (seenRunning) throw new IOException("游戏已退出，但缺少本次临时导出的消费标记。");
                    }
                    else if (seenRunning)
                    {
                        throw new IOException("游戏已退出，但未能导出原文件：" + missing);
                    }
                }
                Thread.Sleep(200);
            }
            throw new IOException("等待 Steam 启动、云同步或游戏自动退出超时。请检查 Steam 窗口。");
        }

        static Package.FileRecord Fingerprint(byte[] data)
        {
            using (var stream = new MemoryStream(data, false))
                return new Package.FileRecord { Length = data.Length, Hash = SafeFs.Hash(stream) };
        }

        static void WriteNew(string path, byte[] data)
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
        }

        static void RemoveOwnedExport(SafeFileHandle directory, string root, string armName,
            Dictionary<string, Package.FileRecord> expected, bool requireAll)
        {
            SafeFs.RequireNoNamedStreams(directory, root);
            var files = new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(root))
                {
                    string name = Path.GetFileName(path);
                    Package.FileRecord known;
                    if (!expected.TryGetValue(name, out known) || files.ContainsKey(name))
                        throw new IOException("临时导出目录包含额外项目：" + path);
                    files.Add(name, SafeFs.PinExactFileForDeletion(path, known.Length, known.Hash));
                }
                if (requireAll && files.Count != expected.Count)
                    throw new IOException("临时导出目录缺少预期文件。");

                SafeFs.RequireNoNamedStreams(directory, root);
                foreach (var file in files)
                    SafeFs.RequireNoNamedStreams(file.Value, Path.Combine(root, file.Key));

                SafeFileHandle arm;
                if (files.TryGetValue(armName, out arm))
                {
                    // Keep the consumed guard in place until the active marker is gone.
                    SafeFs.MarkForDeletion(arm, Path.Combine(root, armName));
                    arm.Dispose();
                    files.Remove(armName);
                }

                foreach (var file in files)
                {
                    SafeFs.MarkForDeletion(file.Value, Path.Combine(root, file.Key));
                    file.Value.Dispose();
                }
                SafeFs.MarkForDeletion(directory, root);
            }
            finally
            {
                foreach (var file in files.Values) file.Dispose();
            }
        }

        static byte[] GenerateEntry(Dictionary<string, string> exported, string armName, string usedName)
        {
            var script = new StringBuilder();
            script.Append("(function(){\r\n")
                .Append("    global.sakuraExportTimer = new Timer(function(){\r\n")
                .Append("        global.sakuraExportTimer.enabled = false;\r\n")
                .Append("        var out = global.System.exePath + \"video/\";\r\n")
                .Append("        try {\r\n")
                .Append("            if (!global.Storages.isExistentStorage(out + \"").Append(armName).Append("\")) return;\r\n")
                .Append("            if (global.Storages.isExistentStorage(out + \"").Append(usedName).Append("\")) return;\r\n");
            foreach (string destination in exported.Values)
                script.Append("            if (global.Storages.isExistentStorage(out + \"")
                    .Append(destination).Append("\")) return;\r\n");
            script.Append("            global.Storages.exportFile(out + \"").Append(armName)
                .Append("\", out + \"").Append(usedName).Append("\");\r\n")
                .Append("            if (!global.Storages.isExistentStorage(out + \"").Append(usedName).Append("\")) return;\r\n")
                .Append("        } catch(e) { return; }\r\n")
                .Append("        try {\r\n");
            foreach (var item in exported)
                script.Append("            global.Storages.exportFile(\"").Append(item.Key)
                    .Append("\", out + \"").Append(item.Value).Append("\");\r\n");
            script.Append("        } catch(e) {}\r\n")
                .Append("        try { global.System.exit(); } catch(e) {}\r\n")
                .Append("    }, \"\");\r\n")
                .Append("    global.sakuraExportTimer.interval = 4200;\r\n")
                .Append("    global.sakuraExportTimer.enabled = true;\r\n")
                .Append("    return %[];\r\n")
                .Append("})()\r\n");
            return Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(script.ToString())).ToArray();
        }
    }
}