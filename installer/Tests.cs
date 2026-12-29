using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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

    static readonly byte[] DeltaSource = Utf8.GetBytes("Original");
    static readonly byte[] DeltaTarget = Utf8.GetBytes("Or+inal");

    static byte[] DeltaBytes(string defect = null)
    {
        using (var memory = new MemoryStream())
        using (var writer = new BinaryWriter(memory, Utf8, true))
        using (var sha = SHA256.Create())
        {
            writer.Write(new[] { (byte)'S', (byte)'9', (byte)'D', (byte)'1' });
            writer.Write(DeltaSource.Length);
            writer.Write(DeltaTarget.Length);
            writer.Write(sha.ComputeHash(DeltaSource));
            writer.Write(defect == "target" ? new byte[32] : sha.ComputeHash(DeltaTarget));
            writer.Write(2);
            writer.Write(defect == "range" ? DeltaSource.Length : 0);
            writer.Write(-1);
            if (defect == "truncated") return memory.ToArray();
            writer.Write((byte)'+');
            writer.Write(4);
            writer.Write(4);
            writer.Write(0);
            if (defect == "trailing") writer.Write((byte)'!');
            return memory.ToArray();
        }
    }

    static Stream DeltaPackage(string defect = null)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            var data = DeltaBytes(defect);
            foreach (var name in new[] { "_patch/scn/b01.txt.scn.s9", "_patch/main/help_conf_sc.txt.s9" })
            {
                using (var entry = zip.CreateEntry(name).Open())
                    entry.Write(data, 0, data.Length);
            }
            using (var entry = zip.CreateEntry("envscript.tjs").Open())
            using (var writer = new StreamWriter(entry, Utf8))
                writer.Write("isolated test entry");
        }
        memory.Position = 0;
        return memory;
    }

    static void DeltaInstallRestore(string game)
    {
        string source = Path.Combine(Directory.GetParent(Directory.GetParent(game).Parent.FullName).FullName, "local-originals");
        Directory.CreateDirectory(source);
        string script = Path.Combine(source, "b01.txt.scn");
        string help = Path.Combine(source, "help_conf_cn.txt");
        File.WriteAllBytes(script, DeltaSource);
        File.WriteAllBytes(help, DeltaSource);

        var actions = new PatchActions(_ => DeltaPackage(), _ => false, (part, path, pack) => pack.ReadOriginals(source));
        Check(actions.Inspect(Episode, game).State == InstallState.Available, "A delta ZIP must inspect without exporting.");
        Check(actions.Install(Episode, game) == "安装完成", "Delta install did not succeed.");
        string video = Path.Combine(game, "video");
        Check(File.ReadAllText(Path.Combine(video, "_patch", "scn", "b01.txt.scn")) == "Or+inal", "Delta script output mismatch.");
        Check(File.ReadAllText(Path.Combine(video, "_patch", "main", "help_conf_sc.txt")) == "Or+inal", "Delta UI output mismatch.");
        Check(Directory.GetFiles(video, "*.s9", SearchOption.AllDirectories).Length == 0, "A raw delta file was installed.");
        Check(File.ReadAllText(script) == "Original" && File.ReadAllText(help) == "Original", "Original fixture files changed.");
        File.Delete(script);
        File.Delete(help);
        var reopened = new PatchActions(_ => DeltaPackage(), _ => false);
        Check(reopened.Inspect(Episode, game).State == InstallState.Installed, "Reopen unexpectedly needed originals.");
        Check(reopened.Restore(Episode, game) == "已恢复原版", "Delta restore unexpectedly needed originals.");
        Check(!Directory.Exists(video), "Delta patch directory remained after restoration.");
        AssertNoStaging(game);
    }

    static void InvalidDeltas(string game)
    {
        var originals = new Dictionary<string, byte[]> {
            { "b01.txt.scn", DeltaSource },
            { "help_conf_cn.txt", DeltaSource }
        };
        Func<Episode, string, Package, Dictionary<string, byte[]>> load = (part, path, pack) => originals;
        foreach (string defect in new[] { "range", "truncated", "trailing", "target" })
        {
            var actions = new PatchActions(_ => DeltaPackage(defect), _ => false, load);
            ExpectRefused(() => actions.Install(Episode, game));
            Check(!Directory.Exists(Path.Combine(game, "video")), "An invalid delta was published: " + defect);
            AssertNoStaging(game);
        }
        originals["help_conf_cn.txt"] = Utf8.GetBytes("Modified");
        var wrongSource = new PatchActions(_ => DeltaPackage(), _ => false, load);
        ExpectRefused(() => wrongSource.Install(Episode, game));
        Check(!Directory.Exists(Path.Combine(game, "video")), "A mismatched original was published.");
        AssertNoStaging(game);
    }

    static bool WriteSimulatedExports(string game, bool interruptAfterConsumption = false)
    {
        string video = Path.Combine(game, "video");
        byte[] bytes = File.ReadAllBytes(Path.Combine(video, "envscript.tjs"));
        Check(bytes[0] == 0xff && bytes[1] == 0xfe, "The temporary entry must be UTF-16LE with a BOM.");
        string script = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        Check(script.Contains("interval = 4200") && script.Contains("global.System.exit()"), "Missing temporary launch control.");
        var consumption = Regex.Match(script, "exportFile\\(out \\+ \"([^\"]+\\.armed)\", out \\+ \"([^\"]+\\.used)\"\\);");
        Check(consumption.Success, "The temporary entry must consume its arm marker.");
        string armed = consumption.Groups[1].Value;
        string used = consumption.Groups[2].Value;
        Check(Path.ChangeExtension(armed, ".used") == used, "The consume marker must belong to the same export session.");
        string beforeConsumption = script.Substring(0, consumption.Index);
        Check(beforeConsumption.Contains("if (!global.Storages.isExistentStorage(out + \"" + armed + "\")) return;")
            && beforeConsumption.Contains("if (global.Storages.isExistentStorage(out + \"" + used + "\")) return;")
            && !beforeConsumption.Contains("System.exit"), "An unarmed or consumed export must return before exiting.");
        var exports = Regex.Matches(script, "exportFile\\(\"([^\"]+)\", out \\+ \"([^\"]+)\"\\);");
        Check(exports.Count == 2, "Unexpected number of requested original files.");
        string afterConsumption = script.Substring(consumption.Index + consumption.Length,
            exports[0].Index - consumption.Index - consumption.Length);
        Check(afterConsumption.Contains("if (!global.Storages.isExistentStorage(out + \"" + used + "\")) return;")
            && afterConsumption.Contains("} catch(e) { return; }"), "A failed consumption must return without exiting.");
        foreach (Match entry in exports)
        {
            string source = entry.Groups[1].Value;
            string target = entry.Groups[2].Value;
            Check(source == "b01.txt.scn" || source == "help_conf_cn.txt", "Unexpected requested Steam asset.");
            Check(target != source && target.StartsWith("local-") && target.EndsWith(".test"), "Export name can collide with the virtual archive.");
            Check(beforeConsumption.Contains("if (global.Storages.isExistentStorage(out + \"" + target + "\")) return;"),
                "An occupied output path must return before consuming or exiting.");
        }

        string armedPath = Path.Combine(video, armed);
        string usedPath = Path.Combine(video, used);
        if (!File.Exists(armedPath) || File.Exists(usedPath)) return false;
        foreach (Match entry in exports)
            if (File.Exists(Path.Combine(video, entry.Groups[2].Value))) return false;
        File.Copy(armedPath, usedPath);
        if (!interruptAfterConsumption)
            foreach (Match entry in exports)
                File.WriteAllBytes(Path.Combine(video, entry.Groups[2].Value), DeltaSource);
        return true;
    }

    static void SimulatedSteamExport(string game)
    {
        bool started = false;
        var actions = new PatchActions(_ => DeltaPackage(), _ => false, (part, path, pack) =>
            SteamOriginals.Export(part, path, pack, (ignored, location) =>
            {
                started = true;
                Check(WriteSimulatedExports(location), "The initial launch did not export.");
                Check(!WriteSimulatedExports(location), "A second launch repeated an already consumed export.");
            }, _ => false, TimeSpan.FromSeconds(1)));
        Check(actions.Install(Episode, game) == "安装完成" && started, "Simulated Steam export did not complete.");
        string video = Path.Combine(game, "video");
        Check(Directory.GetFiles(video, "*", SearchOption.TopDirectoryOnly).Length == 2,
            "The installation retained temporary export files.");
        Check(actions.Restore(Episode, game) == "已恢复原版", "Restore did not remove the reconstructed package.");
        AssertNoStaging(game);
    }

    static void ExportTimeout(string game)
    {
        bool pending = false;
        var actions = new PatchActions(_ => DeltaPackage(), _ => pending, (part, path, pack) =>
            SteamOriginals.Export(part, path, pack, (ignored, location) => { pending = true; },
                _ => pending, TimeSpan.Zero));
        ExpectRefused(() => actions.Install(Episode, game));
        string video = Path.Combine(game, "video");
        Check(Directory.GetFiles(video, "*.armed").Length == 0, "A timed-out extraction remained armed.");
        Check(File.Exists(Path.Combine(video, "envscript.tjs")), "A running session should retain its temporary entry.");
        AssertNoStaging(game);
    }

    static void ExportInterruptedAfterConsumption(string game)
    {
        bool pending = false;
        var actions = new PatchActions(_ => DeltaPackage(), _ => pending, (part, path, pack) =>
            SteamOriginals.Export(part, path, pack, (ignored, location) =>
            {
                Check(WriteSimulatedExports(location, true), "The interrupted launch did not consume its marker.");
                string video = Path.Combine(location, "video");
                Check(Directory.GetFiles(video, "local-*.test").Length == 0, "The interruption should precede all asset exports.");
                Check(!WriteSimulatedExports(location), "A future launch restarted an interrupted consumed export.");
                pending = true;
            }, _ => pending, TimeSpan.Zero));
        ExpectRefused(() => actions.Install(Episode, game));
        string retained = Path.Combine(game, "video");
        Check(Directory.GetFiles(retained, "*.armed").Length == 0, "The interrupted export remained armed.");
        Check(Directory.GetFiles(retained, "*.used").Length == 1, "The consumed marker was not retained.");
        AssertNoStaging(game);
    }

    static void ExportMarkerMismatch(string game)
    {
        var actions = new PatchActions(_ => DeltaPackage(), _ => false, (part, path, pack) =>
            SteamOriginals.Export(part, path, pack, (ignored, location) =>
            {
                WriteSimulatedExports(location);
                string marker = Directory.GetFiles(Path.Combine(location, "video"), "*.used").Single();
                File.WriteAllText(marker, new string('x', (int)new FileInfo(marker).Length), Utf8);
            }, _ => false, TimeSpan.FromSeconds(1)));
        ExpectRefused(() => actions.Install(Episode, game));
        string retained = Path.Combine(game, "video");
        Check(!Directory.Exists(Path.Combine(retained, "_patch")), "A consumed marker with the wrong hash was accepted.");
        Check(File.ReadAllText(Directory.GetFiles(retained, "*.used").Single()) == "xxxxxxxx", "Altered marker was removed.");
        Check(Directory.GetFiles(retained, "*.armed").Length == 0, "Refused export remained armed.");
        AssertNoStaging(game);
    }

    static void ExportExtraFile(string game)
    {
        var actions = new PatchActions(_ => DeltaPackage(), _ => false, (part, path, pack) =>
            SteamOriginals.Export(part, path, pack, (ignored, location) =>
            {
                WriteSimulatedExports(location);
                File.WriteAllText(Path.Combine(location, "video", "user.txt"), "untouched", Utf8);
            }, _ => false, TimeSpan.FromSeconds(1)));
        ExpectRefused(() => actions.Install(Episode, game));
        string video = Path.Combine(game, "video");
        Check(File.ReadAllText(Path.Combine(video, "user.txt")) == "untouched", "Extra file was removed.");
        Check(Directory.GetFiles(video, "*.armed").Length == 0, "A refused extraction remained armed.");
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
            new KeyValuePair<string, Action<string>>("cross_episode_malformed_payload", InvalidPayload),
            new KeyValuePair<string, Action<string>>("delta_install_and_reopen_restore", DeltaInstallRestore),
            new KeyValuePair<string, Action<string>>("delta_corruption_and_source_mismatch", InvalidDeltas),
            new KeyValuePair<string, Action<string>>("simulated_steam_export", SimulatedSteamExport),
            new KeyValuePair<string, Action<string>>("export_timeout_disarms", ExportTimeout),
            new KeyValuePair<string, Action<string>>("export_interrupted_after_consumption", ExportInterruptedAfterConsumption),
            new KeyValuePair<string, Action<string>>("export_marker_hash_mismatch", ExportMarkerMismatch),
            new KeyValuePair<string, Action<string>>("export_extra_file_preserved", ExportExtraFile)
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
