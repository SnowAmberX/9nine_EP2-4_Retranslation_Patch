using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32.SafeHandles;

namespace SakuraSteam
{
    internal enum InstallState
    {
        Missing, Available, Installed, InstalledAfterUpdate, Blocked
    }

    internal sealed class EpisodeStatus
    {
        internal string Path, Message;
        internal InstallState State;

        internal bool IsDetected { get { return !String.IsNullOrEmpty(Path); } }
        internal bool HasPatch { get { return State == InstallState.Installed || State == InstallState.InstalledAfterUpdate; } }
    }

    internal sealed class PatchActions
    {
        const string StagePrefix = ".s9-stage-";
        const string RestorePrefix = ".s9-restore-";
        readonly Func<Episode, Stream> openResource;
        readonly Func<Episode, bool> isRunning;
        readonly Func<Episode, string, Package, Dictionary<string, byte[]>> loadOriginals;

        internal PatchActions(Func<Episode, Stream> resources, Func<Episode, bool> running,
            Func<Episode, string, Package, Dictionary<string, byte[]>> originals = null)
        {
            openResource = resources;
            isRunning = running;
            loadOriginals = originals;
        }

        internal EpisodeStatus Inspect(Episode episode, string rawPath)
        {
            var status = new EpisodeStatus { Path = rawPath, State = InstallState.Missing, Message = "未找到 Steam 安装" };
            if (String.IsNullOrWhiteSpace(rawPath)) return status;
            try
            {
                string path = Steam.Normalize(episode, rawPath);
                status.Path = path;
                using (new SafeFs.PinnedPath(path))
                {
                    string build = Steam.Check(episode, path);
                    string video = Path.Combine(path, "video");
                    if (isRunning(episode))
                    {
                        status.State = InstallState.Blocked;
                        status.Message = "游戏正在运行，请先退出";
                    }
                    else if (SafeFs.Exists(video))
                    {
                        using (var assets = new Package(episode, openResource(episode)))
                        using (var folder = SafeFs.PinDirectory(video))
                            VerifyContents(video, folder, assets);

                        status.State = build == episode.BuildId ? InstallState.Installed : InstallState.InstalledAfterUpdate;
                        status.Message = build == episode.BuildId ? "樱空简中已安装" : "游戏已更新 · 可恢复原版";
                    }
                    else
                    {
                        RequireNoPending(path);
                        RequireBuild(episode, build);
                        status.State = InstallState.Available;
                        status.Message = "可以安装";
                    }
                }
            }
            catch (Exception error)
            {
                status.State = InstallState.Blocked;
                status.Message = error.Message;
            }
            return status;
        }

        internal string Install(Episode episode, string rawPath)
        {
            string path = Steam.Normalize(episode, rawPath);
            string video = Path.Combine(path, "video");
            using (new SafeFs.PinnedPath(path))
            {
                RequireStopped(episode);
                RequireBuild(episode, Steam.Check(episode, path));
                using (var assets = new Package(episode, openResource(episode)))
                {
                    if (SafeFs.Exists(video))
                    {
                        using (var folder = SafeFs.PinDirectory(video)) VerifyContents(video, folder, assets);
                        return "已安装，文件校验通过";
                    }
                    RequireNoPending(path);
                    Dictionary<string, byte[]> originals = null;
                    if (assets.Deltas.Any())
                    {
                        if (loadOriginals == null) throw new IOException("此安装入口没有配置原游戏文件读取方式。");
                        originals = loadOriginals(episode, path, assets);
                        RequireStopped(episode);
                        RequireBuild(episode, Steam.Check(episode, path));
                        if (SafeFs.Exists(video)) throw new IOException("导出后 video 目录仍在，已停止安装。");
                        assets.CheckReconstruction(originals);
                    }

                    string stage = Path.Combine(path, StagePrefix + Guid.NewGuid().ToString("N").Substring(0, 16));
                    SafeFs.NewDirectory(stage);
                    try
                    {
                        using (SafeFs.PinDirectory(stage)) assets.Stage(stage, originals);
                        using (var folder = SafeFs.PinMovableDirectory(stage))
                        {
                            VerifyContents(stage, folder, assets);
                            RequireStopped(episode);
                            RequireBuild(episode, Steam.Check(episode, path));
                            SafeFs.Move(folder, video);
                        }
                    }
                    catch (Exception failure)
                    {
                        TryRemovePristine(stage, assets);
                        if (SafeFs.Exists(stage))
                            throw new IOException("安装中止，暂存目录保留供核对。\n" + stage + "\n" + failure.Message, failure);
                        throw;
                    }
                    return "安装完成";
                }
            }
        }

        internal string Restore(Episode episode, string rawPath)
        {
            string path = Steam.Normalize(episode, rawPath);
            string video = Path.Combine(path, "video");
            using (new SafeFs.PinnedPath(path))
            {
                RequireStopped(episode);
                Steam.Check(episode, path);
                if (!SafeFs.Exists(video))
                {
                    RequireNoPending(path);
                    return "当前为原版";
                }
                using (var assets = new Package(episode, openResource(episode)))
                {
                    string quarantine = Path.Combine(path, RestorePrefix + Guid.NewGuid().ToString("N").Substring(0, 16));
                    using (var folder = SafeFs.PinMovableDirectory(video))
                    {
                        VerifyContents(video, folder, assets);
                        RequireStopped(episode);
                        SafeFs.Move(folder, quarantine);
                        Removal removal;
                        try
                        {
                            removal = new Removal(quarantine, folder, assets);
                        }
                        catch (Exception error)
                        {
                            try { SafeFs.Move(folder, video); }
                            catch (IOException)
                            {
                                throw new IOException("检测到并发改动，目录保留供核对。\n" + quarantine, error);
                            }
                            throw;
                        }

                        try
                        {
                            using (removal) removal.Apply(folder, quarantine);
                            SafeFs.MarkForDeletion(folder, quarantine);
                        }
                        catch (Exception error)
                        {
                            throw new IOException("游戏已恢复使用原版目录。未清理的内容保留在：\n" + quarantine
                                + "\n" + error.Message, error);
                        }
                    }
                    return "已恢复原版";
                }
            }
        }

        void RequireStopped(Episode episode)
        {
            if (isRunning(episode)) throw new IOException("游戏正在运行，请先退出。");
        }

        static void RequireBuild(Episode episode, string build)
        {
            if (!String.Equals(episode.BuildId, build, StringComparison.Ordinal))
                throw new IOException("Steam 版本 " + build + " 与受支持版本 " + episode.BuildId + " 不匹配。");
        }

        static void RequireNoPending(string root)
        {
            foreach (string item in Directory.EnumerateFileSystemEntries(root, ".s9-*"))
            {
                string name = Path.GetFileName(item);
                if (name.StartsWith(StagePrefix, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(RestorePrefix, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("上次操作的目录需要先核对。\n" + item);
            }
        }

        static void VerifyContents(string root, SafeFileHandle folder, Package assets)
        {
            var filenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ValidateTree(root, folder, "", assets, filenames, directories);
            if (!filenames.SetEquals(assets.Files.Keys) || !directories.SetEquals(assets.Directories))
                throw new IOException("video 文件夹的内容不符合本安装器清单。");
        }

        static void ValidateTree(string folder, SafeFileHandle handle, string relative, Package assets,
            HashSet<string> filenames, HashSet<string> directories)
        {
            SafeFs.RequireNoNamedStreams(handle, folder);
            foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                string subpath = Path.Combine(relative, Path.GetFileName(entry));
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("video 包含重解析路径，已停止。\n" + entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!assets.Directories.Contains(subpath) || !directories.Add(subpath))
                        throw new IOException("video 包含额外目录，已保留。\n" + entry);
                    using (var child = SafeFs.PinDirectory(entry)) ValidateTree(entry, child, subpath, assets, filenames, directories);
                }
                else
                {
                    Package.FileRecord expected;
                    if (!assets.Files.TryGetValue(subpath, out expected) || !filenames.Add(subpath))
                        throw new IOException("video 包含额外文件，已保留。\n" + entry);
                    if (SafeFs.HashFile(entry, expected.Length) != expected.Hash)
                        throw new IOException("video 文件已修改，已保留。\n" + entry);
                }
            }
        }

        sealed class Removal : IDisposable
        {
            sealed class Item : IDisposable
            {
                internal string Path;
                internal SafeFileHandle Handle;
                public void Dispose() { Handle.Dispose(); }
            }

            readonly List<Item> opened = new List<Item>();
            readonly List<Item> order = new List<Item>();
            readonly HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<string> directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            internal Removal(string root, SafeFileHandle folder, Package assets)
            {
                try
                {
                    Capture(root, folder, "", assets);
                    if (!files.SetEquals(assets.Files.Keys) || !directories.SetEquals(assets.Directories))
                        throw new IOException("目录在操作期间发生变化，已停止恢复。");
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            void Capture(string folder, SafeFileHandle handle, string relative, Package assets)
            {
                SafeFs.RequireNoNamedStreams(handle, folder);
                foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                {
                    string name = Path.Combine(relative, Path.GetFileName(path));
                    if (assets.Directories.Contains(name) && directories.Add(name))
                    {
                        var item = new Item { Path = path, Handle = SafeFs.PinMovableDirectory(path) };
                        opened.Add(item);
                        Capture(path, item.Handle, name, assets);
                        order.Add(item);
                    }
                    else
                    {
                        Package.FileRecord record;
                        if (!assets.Files.TryGetValue(name, out record) || !files.Add(name))
                            throw new IOException("检测到目录中的额外或重复文件。\n" + path);
                        var item = new Item { Path = path, Handle = SafeFs.PinExactFileForDeletion(path, record.Length, record.Hash) };
                        opened.Add(item);
                        order.Add(item);
                    }
                }
            }

            internal void Apply(SafeFileHandle root, string path)
            {
                foreach (var item in order) SafeFs.RequireNoNamedStreams(item.Handle, item.Path);
                SafeFs.RequireNoNamedStreams(root, path);
                foreach (var item in order)
                {
                    SafeFs.MarkForDeletion(item.Handle, item.Path);
                    item.Dispose();
                }
            }

            public void Dispose()
            {
                for (int i = opened.Count - 1; i >= 0; i--) opened[i].Dispose();
            }
        }

        static void TryRemovePristine(string stage, Package assets)
        {
            try
            {
                using (var folder = SafeFs.PinMovableDirectory(stage))
                {
                    using (var removal = new Removal(stage, folder, assets)) removal.Apply(folder, stage);
                    SafeFs.MarkForDeletion(folder, stage);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
