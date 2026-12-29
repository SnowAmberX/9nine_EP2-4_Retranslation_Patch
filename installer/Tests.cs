using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using SakuraSteam;

internal static class InstallerTests
{
    static readonly Episode Episode = new Episode(2, "1033420", "4060168", "模拟 EP2", "nine_sorairo.exe", 1, 'b', "b01.txt.scn");
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    static string Game(string root)
    {
        string steamapps = Path.Combine(root, "steamapps");
        string game = Path.Combine(steamapps, "common", Episode.SteamFolder);
        Directory.CreateDirectory(game);
        foreach (string file in new[] { Episode.ExeName, "data.xp3", "steam.xp3", "video.xp3" })
            File.WriteAllText(Path.Combine(game, file), "fixture-" + file, Utf8);
        WriteManifest(steamapps, Episode.BuildId);
        return game;
    }

    static void WriteManifest(string steamapps, string build)
    {
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_" + Episode.AppId + ".acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\"" + Episode.AppId + "\"\n\t\"installdir\"\t\"" + Episode.SteamFolder
            + "\"\n\t\"buildid\"\t\"" + build + "\"\n}\n", Utf8);
    }

    static Stream Payload(params string[] names)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (string name in names)
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), Utf8))
                    writer.Write("fixture:" + name);
        memory.Position = 0;
        return memory;
    }

    static Stream GoodPackage()
    {
        return Payload("envscript.tjs", "_patch/scn/b01.txt.scn");
    }

    static PatchActions Actions(Func<Episode, bool> running)
    {
        return new PatchActions(_ => GoodPackage(), running);
    }

    static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    static void ExpectRefused(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("A rejected operation reported success.");
    }

    static void AssertNoStaging(string game)
    {
        Check(Directory.GetFileSystemEntries(game, ".s9-*").Length == 0, "Owned staging folder was not retired.");
    }

    static void Basic(string game)
    {
        var actions = Actions(_ => false);
        Check(actions.Inspect(Episode, game).State == InstallState.Available, "Expected available Steam fixture.");
        Check(actions.Install(Episode, game) == "安装完成", "Expected first install.");
        Check(actions.Inspect(Episode, game).State == InstallState.Installed, "Expected full content check to succeed.");
        Check(actions.Install(Episode, game) == "已安装，文件校验通过", "Install should be idempotent.");
        Check(actions.Restore(Episode, game) == "已恢复原版", "Expected restore.");
        Check(actions.Restore(Episode, game) == "当前为原版", "Restore should be idempotent.");
        Check(!Directory.Exists(Path.Combine(game, "video")), "Expected patch folder removal.");
        Check(File.ReadAllText(Path.Combine(game, "video.xp3")) == "fixture-video.xp3", "Original file was changed.");
        AssertNoStaging(game);
    }

    static void Conflicts(string game)
    {
        var actions = Actions(_ => false);
        var video = Path.Combine(game, "video");
        File.WriteAllText(video, "user conflict", Utf8);
        ExpectRefused(() => actions.Install(Episode, game));
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(File.ReadAllText(video) == "user conflict", "Existing user file was changed.");
        File.Delete(video);

        Directory.CreateDirectory(video);
        ExpectRefused(() => actions.Install(Episode, game));
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(Directory.Exists(video), "Existing user folder was moved or removed.");
        Directory.Delete(video);
        AssertNoStaging(game);
    }

    static void Changed(string game)
    {
        var actions = Actions(_ => false);
        actions.Install(Episode, game);
        var video = Path.Combine(game, "video");
        var env = Path.Combine(video, "envscript.tjs");
        string original = File.ReadAllText(env);
        File.WriteAllText(env, new string('x', original.Length), Utf8);
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(File.ReadAllText(env).StartsWith("x"), "Changed file was touched.");
        File.WriteAllText(env, original, Utf8);
        var extra = Path.Combine(video, "user-data");
        File.WriteAllText(extra, "user data", Utf8);
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(File.ReadAllText(extra) == "user data", "Additional file was touched.");
        File.Delete(extra);
        Directory.CreateDirectory(extra);
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(Directory.Exists(extra), "Additional empty directory was touched.");
        Directory.Delete(extra);
        File.WriteAllText(Path.Combine(video, Package.OwnerFile), "tampered manifest", Utf8);
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(Directory.Exists(video), "False owner marker led to removal.");
        AssertNoStaging(game);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool DeleteFile(string path);

    static FileStream TestStream(string stream, bool create)
    {
        var access = create ? FileAccess.Write : FileAccess.Read;
        var share = FileShare.Read | FileShare.Write | FileShare.Delete;
        var handle = CreateFile(stream, create ? 0x40000000U : 0x80000000U, share,
            IntPtr.Zero, create ? 1U : 3U, 0x02000000U, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw new IOException("Could not open isolated alternate stream: " + stream, error);
        }
        try { return new FileStream(handle, access); }
        catch { handle.Dispose(); throw; }
    }

    static void WriteTestStream(string path)
    {
        using (var output = TestStream(path, true))
        using (var writer = new StreamWriter(output, Utf8))
            writer.Write("preserve this user stream");
    }

    static void VerifyAndRemoveTestStream(string path)
    {
        using (var input = TestStream(path, false))
        using (var reader = new StreamReader(input, Utf8))
            Check(reader.ReadToEnd() == "preserve this user stream", "Named stream contents were changed.");
        if (!DeleteFile(path)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static void ExpectNamedStreamRefused(Action action)
    {
        try { action(); }
        catch (IOException error)
        {
            if (error.Message.Contains("命名数据流")) return;
            throw;
        }
        throw new InvalidOperationException("An operation with a named stream reported success.");
    }
    static void AlternateStreams(string game)
    {
        var actions = Actions(_ => false);
        actions.Install(Episode, game);
        string video = Path.Combine(game, "video");
        string script = Path.Combine(video, "_patch", "scn", "b01.txt.scn");
        string marker = Path.Combine(video, Package.OwnerFile);
        string nestedDirectory = Path.GetDirectoryName(script);

        foreach (string item in new[] { script, marker, nestedDirectory, video })
        {
            string namedStream = item + ":sakura-user-test";
            WriteTestStream(namedStream);
            var state = actions.Inspect(Episode, game);
            Check(state.State == InstallState.Blocked && state.Message.Contains("命名数据流"),
                "The original video tree with a named stream should be blocked: " + item +
                ". Actual state: " + state.State + " (" + state.Message + ").");
            ExpectNamedStreamRefused(() => actions.Restore(Episode, game));
            Check(File.Exists(script) && File.Exists(marker), "Blocked recovery changed the active video tree.");
            VerifyAndRemoveTestStream(namedStream);
            AssertNoStaging(game);
        }

        // Streams are checked again on the same handle used for deletion.
        string lateFileStream = script + ":sakura-late-test";
        using (var handle = SafeFs.PinExactFileForDeletion(script, new FileInfo(script).Length, HashPath(script)))
        {
            WriteTestStream(lateFileStream);
            ExpectNamedStreamRefused(() => SafeFs.MarkForDeletion(handle, script));
        }
        VerifyAndRemoveTestStream(lateFileStream);

        string lateDirectoryStream = video + ":sakura-late-test";
        using (var handle = SafeFs.PinMovableDirectory(video))
        {
            WriteTestStream(lateDirectoryStream);
            ExpectNamedStreamRefused(() => SafeFs.MarkForDeletion(handle, video));
        }
        VerifyAndRemoveTestStream(lateDirectoryStream);

        Check(actions.Restore(Episode, game) == "已恢复原版", "Restoration should pass after removing all named streams.");
        Check(!Directory.Exists(video), "Clean patch directory should have been removed.");
        AssertNoStaging(game);
    }

    static string HashPath(string path)
    {
        using (var input = SafeFs.ReadFile(path)) return SafeFs.Hash(input);
    }

    static void Version(string game)
    {
        var actions = Actions(_ => false);
        string steamapps = Directory.GetParent(game).Parent.FullName;
        WriteManifest(steamapps, "4060169");
        ExpectRefused(() => actions.Install(Episode, game));
        WriteManifest(steamapps, Episode.BuildId);
        actions.Install(Episode, game);
        WriteManifest(steamapps, "4060169");
        Check(actions.Inspect(Episode, game).State == InstallState.InstalledAfterUpdate, "Updated game must allow restoration.");
        actions.Restore(Episode, game);
        Check(!Directory.Exists(Path.Combine(game, "video")), "Updated game patch was not removed.");
    }

    static void RunningAndRollback(string game)
    {
        using (var process = Process.GetCurrentProcess())
        {
            var current = new Episode(2, "", "", "", process.ProcessName + ".exe", 1, 'b', "");
            Check(Steam.IsRunning(current), "Expected real process enumeration to find the test process.");
        }
        var absent = new Episode(2, "", "", "", Guid.NewGuid().ToString("N") + ".exe", 1, 'b', "");
        Check(!Steam.IsRunning(absent), "Expected a unique unused process name to be absent.");

        var running = Actions(_ => true);
        ExpectRefused(() => running.Install(Episode, game));
        Check(!Directory.Exists(Path.Combine(game, "video")), "Running game was affected.");

        int checks = 0;
        running = Actions(_ => ++checks == 2);
        ExpectRefused(() => running.Install(Episode, game));
        Check(checks == 2, "Expected running check again before publishing.");
        AssertNoStaging(game);

        var actions = Actions(_ => false);
        actions.Install(Episode, game);
        running = Actions(_ => true);
        ExpectRefused(() => running.Restore(Episode, game));
        string video = Path.Combine(game, "video");
        using (var reader = new FileStream(Path.Combine(video, "envscript.tjs"), FileMode.Open, FileAccess.Read, FileShare.Read))
            ExpectRefused(() => actions.Restore(Episode, game));
        Check(actions.Inspect(Episode, game).State == InstallState.Installed, "Failed restore changed active files.");
        AssertNoStaging(game);
        actions.Restore(Episode, game);
    }

    static void InvalidPayload(string game)
    {
        string[] invalidScriptNames = {
            "_patch/scn/c01a.txt.scn", "../outside.txt", "C:/absolute.txt", "_patch/scn/CON.txt",
            "_patch/scn/b01.txt.scn/../../outside.txt", "_patch/scn/b01.txt.scn:bad"
        };
        foreach (string entry in invalidScriptNames)
        {
            var action = new PatchActions(_ => Payload("envscript.tjs", entry), _ => false);
            ExpectRefused(() => action.Install(Episode, game));
        }
        var duplicate = new PatchActions(_ => Payload("envscript.tjs", "Envscript.tjs", "_patch/scn/b01.txt.scn"), _ => false);
        ExpectRefused(() => duplicate.Install(Episode, game));
        var wrongCount = new PatchActions(_ => Payload("envscript.tjs", "_patch/scn/b01.txt.scn", "_patch/scn/b02.txt.scn"), _ => false);
        ExpectRefused(() => wrongCount.Install(Episode, game));
        Check(!Directory.Exists(Path.Combine(game, "video")), "Invalid payload created game files.");
        AssertNoStaging(game);
    }

    static void Reparse(string game, string isolatedDestination)
    {
        var actions = Actions(_ => false);
        ExpectRefused(() => actions.Install(Episode, game));
        ExpectRefused(() => actions.Restore(Episode, game));
        Check(File.ReadAllText(Path.Combine(isolatedDestination, "owned-by-user.txt")) == "untouched", "Reparse target was changed.");
    }

    public static void Main(string[] args)
    {
        Console.OutputEncoding = Utf8;
        if (args.Length == 2 && args[0] == "packages")
        {
            foreach (var part in Episode.Known)
            {
                using (var package = new Package(part, File.OpenRead(Path.Combine(args[1], part.ResourceName))))
                    Check(package.Files.Count == part.ScriptCount + 2, "Unexpected mock archive metadata.");
                Console.WriteLine("PASS package EP" + part.Number);
            }
            return;
        }
        if (args.Length == 3 && args[0] == "reparse")
        {
            Reparse(args[1], args[2]);
            Console.WriteLine("PASS reparse path");
            return;
        }
        string basePath = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(basePath);
        var tests = new KeyValuePair<string, Action<string>>[] {
            new KeyValuePair<string, Action<string>>("install_restore_idempotence", Basic),
            new KeyValuePair<string, Action<string>>("existing_video_conflicts", Conflicts),
            new KeyValuePair<string, Action<string>>("changed_file_manifest_extra_entries", Changed),
            new KeyValuePair<string, Action<string>>("alternate_streams_preserved", AlternateStreams),
            new KeyValuePair<string, Action<string>>("build_mismatch_update_restore", Version),
            new KeyValuePair<string, Action<string>>("process_guard_rollback", RunningAndRollback),
            new KeyValuePair<string, Action<string>>("cross_episode_malformed_payload", InvalidPayload)
        };
        foreach (var test in tests)
        {
            Console.WriteLine("RUN " + test.Key);
            try
            {
                test.Value(Game(Path.Combine(basePath, test.Key)));
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("FAIL " + test.Key);
                for (Exception cause = error; cause != null; cause = cause.InnerException)
                    Console.Error.WriteLine(cause.GetType().FullName + ": " + cause.Message);
                Environment.ExitCode = 1;
                return;
            }
            Console.WriteLine("PASS " + test.Key);
        }
    }
}
