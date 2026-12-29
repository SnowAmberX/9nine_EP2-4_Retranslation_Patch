using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using SakuraSteam;

internal static class TestRealPayload
{
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static string CheckedInstallerPath(string raw, string fixtureParent)
    {
        string workspace = Directory.GetParent(fixtureParent).FullName;
        string installer = Path.GetFullPath(raw);
        string prefix = workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Require(installer.StartsWith(prefix, StringComparison.OrdinalIgnoreCase),
            "安装器 EXE 须位于当前任务工作区。");
        Require(String.Equals(Path.GetExtension(installer), ".exe", StringComparison.OrdinalIgnoreCase),
            "只接受明确指定的安装器 EXE 路径。");
        return installer;
    }

    static Dictionary<string, string> CreateOriginals(Episode episode, string game, string manifest)
    {
        Directory.CreateDirectory(game);
        var originals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in new[] { episode.ExeName, "data.xp3", "steam.xp3", "video.xp3" })
        {
            string path = Path.Combine(game, name);
            File.WriteAllText(path, "isolated-original:" + episode.AppId + ":" + name, Utf8);
            using (var input = SafeFs.ReadFile(path)) originals.Add(path, SafeFs.Hash(input));
        }
        string body = "\"AppState\"\n{\n\t\"appid\"\t\"" + episode.AppId + "\"\n\t\"installdir\"\t\""
            + episode.SteamFolder + "\"\n\t\"buildid\"\t\"" + episode.BuildId + "\"\n}\n";
        File.WriteAllText(manifest, body, Utf8);
        using (var input = SafeFs.ReadFile(manifest)) originals.Add(manifest, SafeFs.Hash(input));
        return originals;
    }

    static void CheckOriginals(Dictionary<string, string> originals, string phase)
    {
        foreach (var original in originals)
            using (var input = SafeFs.ReadFile(original.Key))
                Require(SafeFs.Hash(input) == original.Value, phase + "改动了原始模拟文件：" + original.Key);
    }

    static void CheckStatus(PatchActions actions, Episode episode, string game, InstallState expected, string phase)
    {
        var status = actions.Inspect(episode, game);
        Require(status.State == expected, phase + "应报告 " + expected + "，实际为 " + status.State + "。"
            + Environment.NewLine + status.Message);
    }

    static void CheckEpisode(Assembly installer, Episode episode, string fixture, string originalDirectory)
    {
        Func<Episode, Stream> getResource = part => installer.GetManifestResourceStream(part.ResourceName);
        string hash;
        long size;
        using (var resource = getResource(episode))
        {
            Require(resource != null, "找不到内嵌资源 " + episode.ResourceName);
            size = resource.Length;
            hash = SafeFs.Hash(resource);
        }

        int files;
        using (var package = new Package(episode, getResource(episode)))
            files = package.Files.Count - 1;

        string steamApps = Path.Combine(fixture, "ep" + episode.Number, "steamapps");
        string game = Path.Combine(steamApps, "common", episode.SteamFolder);
        string manifest = Path.Combine(steamApps, "appmanifest_" + episode.AppId + ".acf");
        var originals = CreateOriginals(episode, game, manifest);
        var before = new HashSet<string>(Directory.GetFileSystemEntries(game), StringComparer.OrdinalIgnoreCase);

        var install = new PatchActions(getResource, _ => false, (part, _, assets) =>
        {
            Require(originalDirectory != null, "差分安装器的隔离验证需要 -OriginalDirectory。");
            return assets.ReadOriginals(Path.Combine(originalDirectory, part.Number.ToString(), "original"));
        });
        CheckStatus(install, episode, game, InstallState.Available, "安装前");
        install.Install(episode, game);
        CheckOriginals(originals, "安装");
        var expected = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        expected.Add(Path.Combine(game, "video"));
        Require(expected.SetEquals(Directory.GetFileSystemEntries(game)), "安装产生了 video 以外的项目。");

        // A new actions instance independently reopens the installed tree and the embedded ZIP.
        var reopened = new PatchActions(getResource, _ => false);
        CheckStatus(reopened, episode, game, InstallState.Installed, "重开识别");
        reopened.Restore(episode, game);
        CheckStatus(new PatchActions(getResource, _ => false), episode, game, InstallState.Available, "恢复后");
        CheckOriginals(originals, "恢复");
        Require(before.SetEquals(Directory.GetFileSystemEntries(game)), "恢复后模拟游戏目录未回到原样。");

        Console.WriteLine("PASS EP{0} ZIP={1} bytes SHA256={2} files={3} scripts={4} 安装、重开识别、原样恢复",
            episode.Number, size, hash, files, episode.ScriptCount);
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Utf8;
        if (args.Length < 1 || args.Length > 2)
        {
            Console.Error.WriteLine("用法：TestRealPayload.exe <工作区内安装器 EXE> [本次工作区原版导出目录]");
            return 2;
        }

        try
        {
            string fixture = AppDomain.CurrentDomain.BaseDirectory;
            string originalDirectory = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
            if (originalDirectory != null)
            {
                string workspace = new DirectoryInfo(fixture).Parent.Parent.Parent.FullName;
                string prefix = workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                Require(originalDirectory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase),
                    "原版导出目录须位于安装器项目的工作区内。");
            }
            string installerPath = CheckedInstallerPath(args[0], new DirectoryInfo(fixture).Parent.FullName);
            using (new SafeFs.PinnedPath(Path.GetDirectoryName(installerPath)))
            using (SafeFs.ReadFile(installerPath))
            {
                var installer = Assembly.ReflectionOnlyLoadFrom(installerPath);
                string[] names = installer.GetManifestResourceNames();
                Require(Episode.Known.All(part => names.Count(name => name == part.ResourceName) == 1),
                    "安装器必须各有且只有一个 2.zip、3.zip、4.zip 内嵌资源。");

                bool failed = false;
                foreach (var part in Episode.Known)
                {
                    try { CheckEpisode(installer, part, fixture, originalDirectory); }
                    catch (Exception error)
                    {
                        failed = true;
                        Console.Error.WriteLine("FAIL EP{0}: {1}", part.Number, error);
                    }
                }
                return failed ? 1 : 0;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL 安装器载荷测试准备失败：{0}", error);
            return 1;
        }
    }
}
