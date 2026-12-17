using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ReduxInstaller.Services;

// Console smoke test for the installer engine. Everything happens in a temp folder.
var work = Path.Combine(Path.GetTempPath(), "redux_engine_smoke_" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(work);
Environment.SetEnvironmentVariable("REDUX_INSTALLER_HOME", Path.Combine(work, "appdata"));

var passed = 0;
var failed = 0;

void Check(bool condition, string name)
{
    if (condition) { passed++; Console.WriteLine($"  ok    {name}"); }
    else { failed++; Console.WriteLine($"  FAIL  {name}"); }
}

void Section(string title) => Console.WriteLine($"\n== {title}");

string Read(string path) => File.ReadAllText(path);

void Write(string path, string content)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
}

string TreeHash(string root, string? excludeFolder = null)
{
    var sb = new StringBuilder();
    foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
    {
        var rel = Path.GetRelativePath(root, file);
        if (excludeFolder != null && rel.StartsWith(excludeFolder, StringComparison.OrdinalIgnoreCase)) continue;
        sb.Append(rel).Append('|').Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))).Append('\n');
    }
    foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
    {
        sb.Append("D|").Append(Path.GetRelativePath(root, dir)).Append('\n');
    }
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
}

string MakeZip(string name, params (string Path, string Content)[] entries)
{
    var path = Path.Combine(work, name);
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    foreach (var (entryPath, content) in entries)
    {
        var entry = zip.CreateEntry(entryPath);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
    return path;
}

string NewGame(string name)
{
    var gta = Path.Combine(work, name);
    Write(Path.Combine(gta, "GTA5.exe"), "EXE");
    Write(Path.Combine(gta, "common.rpf"), "ORIGINAL-COMMON");
    Write(Path.Combine(gta, "x64a.rpf"), "ORIGINAL-X64A");
    Write(Path.Combine(gta, "update", "update.rpf"), "ORIGINAL-UPDATE");
    Write(Path.Combine(gta, "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf"), "ORIGINAL-WEAPONS");
    File.SetAttributes(Path.Combine(gta, "common.rpf"), FileAttributes.ReadOnly); // read-only originals must still work
    return gta;
}

var engine = ModInstallService.Instance;

try
{
    // ------------------------------------------------------------------
    Section("Root detection");
    {
        var a = ModLayout.DetectRoot(new[] { "update/update.rpf", "x64/audio/sfx/a.rpf", "readme.txt" });
        Check(a.Prefix == "" && a.LooksLikeGtaMod, "files at archive root");

        var b = ModLayout.DetectRoot(new[] { "Redux v1/Redux/update/update.rpf", "Redux v1/Redux/x64/a.rpf", "Redux v1/readme.txt" });
        Check(b.Prefix == "Redux v1/Redux", "nested wrapper folders");

        var c = ModLayout.DetectRoot(new[] { "update/x64/dlcpacks/patchday1ng/dlc.rpf" });
        Check(c.Prefix == "", "'update/x64' does not win over 'update'");

        var d = ModLayout.DetectRoot(new[] { "Low/update/update.rpf", "High/update/update.rpf" });
        Check(d.Variants.Count == 2 && d.Variants.Contains("Low") && d.Variants.Contains("High"), "two editions reported as variants");

        var e = ModLayout.DetectRoot(new[] { "Stuff/a.bin", "Stuff/b/c.bin" });
        Check(!e.LooksLikeGtaMod && e.Prefix == "Stuff", "unknown content: single top folder stripped");

        var f = ModLayout.DetectRoot(new[] { "pack/x64a.rpf", "pack/common.rpf", "__MACOSX/pack/._x64a.rpf" });
        Check(f.Prefix == "pack", "packed rpf names are markers, __MACOSX ignored");

        Check(ModLayout.MapToRelativePath("a/../../evil.txt", "", out _) == null, "zip slip segment rejected");
        Check(ModLayout.MapToRelativePath("GTA5.exe", "", out var prot) == null && prot, "game exe is protected");
        Check(ModLayout.MapToRelativePath("readme.txt", "", out _) == null, "root readme skipped");
        Check(ModLayout.MapToRelativePath("commandline.txt", "", out _) == "commandline.txt", "commandline.txt kept");
        Check(ModLayout.MapToRelativePath("m/update/update.rpf", "m", out _) == "update\\update.rpf", "prefix stripped");
    }

    // ------------------------------------------------------------------
    Section("Install → verify → second mod → game update → remove");
    {
        var gta = NewGame("gta1");
        var cleanHash = TreeHash(gta);

        var zip1 = MakeZip("mod1.zip",
            ("Redux Pack/readme.txt", "hello"),
            ("Redux Pack/Redux/update/update.rpf", "MOD1-UPDATE"),
            ("Redux Pack/Redux/common.rpf", "MOD1-COMMON"),
            ("Redux Pack/Redux/x64/audio/sfx/WEAPONS_PLAYER.rpf", "MOD1-WEAPONS"),
            ("Redux Pack/Redux/update/x64/dlcpacks/redux/dlc.rpf", "MOD1-DLC"),
            ("Redux Pack/Redux/GTA5.exe", "HACKED"),
            ("Redux Pack/Redux/Thumbs.db", "junk"));

        var plan = engine.Analyze(zip1, gta);
        Check(plan.RootPrefix == "Redux Pack/Redux", "plan: root prefix");
        Check(plan.Files.Count == 4 && plan.ReplaceCount == 3 && plan.NewCount == 1, $"plan: 3 replace + 1 new (got {plan.ReplaceCount}/{plan.NewCount})");
        Check(plan.ProtectedCount == 1, "plan: exe counted as protected");
        Check(TreeHash(gta) == cleanHash, "analyze does not touch the game");

        engine.Install(plan, gta, new InstalledPackage { Name = "Mod One", Version = "1.0" }, null, CancellationToken.None);

        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "MOD1-UPDATE", "mod file installed");
        Check(Read(Path.Combine(gta, "common.rpf")) == "MOD1-COMMON", "read-only original replaced");
        Check(Read(Path.Combine(gta, "GTA5.exe")) == "EXE", "game exe untouched");
        Check(!File.Exists(Path.Combine(gta, "readme.txt")) && !File.Exists(Path.Combine(gta, "Thumbs.db")), "junk not installed");
        Check(Read(Path.Combine(ModInstallService.GetBackupFolder(gta), "update", "update.rpf")) == "ORIGINAL-UPDATE", "original saved in backup");
        Check(!Directory.GetFiles(gta, "*.rdxtmp", SearchOption.AllDirectories).Any(), "no temp files left");

        var manifest = engine.LoadManifest(gta);
        Check(manifest != null && manifest.Files.Count == 4 && manifest.ReplacedCount == 3 && manifest.AddedCount == 1, "manifest written");
        Check(manifest?.LatestPackage?.Name == "Mod One", "manifest: package recorded");
        Check(engine.GetHealth(gta, manifest!).IsHealthy, "health: all intact");

        // Second mod over the first one
        var zip2 = MakeZip("mod2.zip",
            ("update/update.rpf", "MOD2-UPDATE"),
            ("x64a.rpf", "MOD2-X64A"),
            ("mods/extra.rpf", "MOD2-EXTRA"));
        var plan2 = engine.Analyze(zip2, gta);
        engine.Install(plan2, gta, new InstalledPackage { Name = "Mod Two" }, null, CancellationToken.None);

        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "MOD2-UPDATE", "second mod overwrote the first");
        Check(Read(Path.Combine(ModInstallService.GetBackupFolder(gta), "update", "update.rpf")) == "ORIGINAL-UPDATE",
            "backup still holds the ORIGINAL, not mod 1");
        manifest = engine.LoadManifest(gta)!;
        Check(manifest.Files.Count == 6 && manifest.Packages.Count == 2, "manifest merged (6 files, 2 packages)");

        // The game updates one file behind our back
        var weapons = Path.Combine(gta, "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf");
        File.WriteAllText(weapons, "GAME-UPDATE-NEW-WEAPONS");
        File.SetLastWriteTimeUtc(weapons, DateTime.UtcNow.AddMinutes(5));
        var health = engine.GetHealth(gta, manifest);
        Check(health.Changed == 1 && health.Intact == 5, $"health: 1 changed (got {health.Changed})");

        var result = engine.Uninstall(gta, restoreChangedFiles: false, null);
        Check(result.Restored == 3 && result.Removed == 2 && result.KeptChanged == 1 && result.Failed == 0,
            $"uninstall counts (restored {result.Restored}, removed {result.Removed}, kept {result.KeptChanged}, failed {result.Failed})");
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "ORIGINAL-UPDATE", "original restored");
        Check(Read(Path.Combine(gta, "common.rpf")) == "ORIGINAL-COMMON", "read-only original restored");
        Check(Read(weapons) == "GAME-UPDATE-NEW-WEAPONS", "file updated by the game was kept");
        Check(!Directory.Exists(Path.Combine(gta, "mods")) && !Directory.Exists(Path.Combine(gta, "update", "x64")), "empty mod folders removed");
        Check(!Directory.Exists(ModInstallService.GetStateFolder(gta)), "state folder removed");
        Check(engine.LoadManifest(gta) == null, "nothing installed any more");
    }

    // ------------------------------------------------------------------
    Section("Remove with 'restore originals anyway'");
    {
        var gta = NewGame("gta2");
        var cleanHash = TreeHash(gta);
        var zip = MakeZip("mod3.zip", ("update/update.rpf", "MOD"), ("scripts/a.asi", "ASI"));
        engine.Install(engine.Analyze(zip, gta), gta, new InstalledPackage { Name = "M" }, null, CancellationToken.None);

        var target = Path.Combine(gta, "update", "update.rpf");
        File.WriteAllText(target, "USER-EDITED");
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddMinutes(9));

        var result = engine.Uninstall(gta, restoreChangedFiles: true, null);
        Check(result.Restored == 1 && result.Removed == 1 && result.KeptChanged == 0, "forced restore counts");
        File.SetAttributes(Path.Combine(gta, "common.rpf"), FileAttributes.ReadOnly);
        Check(TreeHash(gta) == cleanHash, "game folder is byte-identical to the clean state");
    }

    // ------------------------------------------------------------------
    Section("Cancel in the middle → automatic rollback");
    {
        var gta = NewGame("gta3");
        var cleanHash = TreeHash(gta);

        var big = new string('X', 6 * 1024 * 1024);
        var zip = MakeZip("mod_big.zip",
            ("common.rpf", "MOD-COMMON"),
            ("update/update.rpf", big),
            ("x64a.rpf", "MOD-X64A"),
            ("mods/new.rpf", "NEW"));

        var plan = engine.Analyze(zip, gta);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<InstallProgress>(p =>
        {
            if (p.Stage == InstallStage.Installing && p.FilesDone >= 2) cts.Cancel(); // two files are already in place
        });

        var cancelled = false;
        try
        {
            engine.Install(plan, gta, new InstalledPackage { Name = "Big" }, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Check(cancelled, "install threw OperationCanceledException");
        Check(TreeHash(gta) == cleanHash, "game folder identical after rollback (no temp files, no state folder)");
    }

    // ------------------------------------------------------------------
    Section("Cancel during a re-install keeps the first mod consistent");
    {
        var gta = NewGame("gta4");
        var zip1 = MakeZip("base.zip", ("update/update.rpf", "BASE"));
        engine.Install(engine.Analyze(zip1, gta), gta, new InstalledPackage { Name = "Base" }, null, CancellationToken.None);

        var zip2 = MakeZip("over.zip", ("common.rpf", new string('Y', 4 * 1024 * 1024)), ("x64a.rpf", "OVER"));
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<InstallProgress>(p => { if (p.FilesDone >= 1) cts.Cancel(); });
        try { engine.Install(engine.Analyze(zip2, gta), gta, new InstalledPackage { Name = "Over" }, progress, cts.Token); }
        catch (OperationCanceledException) { }

        var manifest = engine.LoadManifest(gta);
        Check(manifest is { Files.Count: 1, Packages.Count: 1 }, "manifest still describes only the first mod");
        Check(Read(Path.Combine(gta, "common.rpf")) == "ORIGINAL-COMMON", "second mod fully rolled back");
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "BASE", "first mod still installed");
    }

    // ------------------------------------------------------------------
    Section("Bad archives");
    {
        var gta = NewGame("gta5");
        var garbage = Path.Combine(work, "garbage.zip");
        File.WriteAllBytes(garbage, RandomNumberGenerator.GetBytes(4096));
        try { engine.Analyze(garbage, gta); Check(false, "garbage rejected"); }
        catch (ArchiveException ex) { Check(ex.Error == ArchiveError.NotAnArchive, $"garbage rejected ({ex.Error})"); }

        var html = Path.Combine(work, "page.zip");
        File.WriteAllText(html, "<html><body>Sign in</body></html>");
        try { engine.Analyze(html, gta); Check(false, "html rejected"); }
        catch (ArchiveException ex) { Check(ex.Error == ArchiveError.NotAnArchive, $"html rejected ({ex.Error})"); }

        // A download that was cut off: random (incompressible) payload, half of the file is missing.
        var fullPath = Path.Combine(work, "full.zip");
        using (var zip = ZipFile.Open(fullPath, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("common.rpf").Open()) s.Write(Encoding.UTF8.GetBytes("MOD-COMMON"));
            using (var s = zip.CreateEntry("update/update.rpf").Open()) s.Write(RandomNumberGenerator.GetBytes(400_000));
        }

        var truncated = Path.Combine(work, "truncated.zip");
        var fullBytes = File.ReadAllBytes(fullPath);
        File.WriteAllBytes(truncated, fullBytes.Take(fullBytes.Length / 2).ToArray());

        File.SetAttributes(Path.Combine(gta, "common.rpf"), FileAttributes.ReadOnly);
        var cleanBefore = TreeHash(gta);
        var rejected = false;
        try
        {
            var plan = engine.Analyze(truncated, gta);
            engine.Install(plan, gta, new InstalledPackage { Name = "Truncated" }, null, CancellationToken.None);
        }
        catch (ArchiveException)
        {
            rejected = true;
        }

        Check(rejected, "truncated archive rejected (at analysis or while unpacking)");
        Check(TreeHash(gta) == cleanBefore, "truncated archive left the game folder untouched");
    }

    // ------------------------------------------------------------------
    Section("7z / RAR archives (need 7-Zip / WinRAR on this PC to build the samples)");
    {
        var sevenZip = new[] { @"C:\Program Files\7-Zip\7z.exe", @"C:\Program Files (x86)\7-Zip\7z.exe" }.FirstOrDefault(File.Exists);
        var rar = new[] { @"C:\Program Files\WinRAR\Rar.exe", @"C:\Program Files (x86)\WinRAR\Rar.exe" }.FirstOrDefault(File.Exists);

        var source = Path.Combine(work, "src7z");
        Write(Path.Combine(source, "My Redux", "update", "update.rpf"), "SEVEN-UPDATE");
        Write(Path.Combine(source, "My Redux", "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf"), "SEVEN-WEAPONS");
        Write(Path.Combine(source, "My Redux", "mods", "n.rpf"), "SEVEN-NEW");
        Write(Path.Combine(source, "Установка.txt"), "інструкція");

        void RoundTrip(string label, string archivePath)
        {
            var gta = NewGame("gta_" + label);
            File.SetAttributes(Path.Combine(gta, "common.rpf"), FileAttributes.Normal);
            var clean = TreeHash(gta);
            var plan = engine.Analyze(archivePath, gta);
            Check(plan.RootPrefix == "My Redux" && plan.Files.Count == 3, $"{label}: analyzed ({plan.Format}, {plan.Files.Count} files)");
            engine.Install(plan, gta, new InstalledPackage { Name = label }, null, CancellationToken.None);
            Check(Read(Path.Combine(gta, "update", "update.rpf")) == "SEVEN-UPDATE", $"{label}: installed");
            engine.Uninstall(gta, false, null);
            Check(TreeHash(gta) == clean, $"{label}: removed cleanly");
        }

        if (sevenZip != null)
        {
            var archive = Path.Combine(work, "mod.7z");
            Run(sevenZip, $"a -t7z -ms=on \"{archive}\" \"{Path.Combine(source, "*")}\"");
            RoundTrip("7z-solid", archive);
        }
        else
        {
            // Windows ships bsdtar, which can write 7z archives.
            var tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            var archive = Path.Combine(work, "mod_tar.7z");
            if (File.Exists(tar))
            {
                Run(tar, $"--format=7zip -cf \"{archive}\" -C \"{source}\" .");
            }

            if (File.Exists(archive)) RoundTrip("7z", archive);
            else Console.WriteLine("  skip  no tool to build a 7z sample - 7z round trip not run");
        }

        if (rar != null)
        {
            var archive = Path.Combine(work, "mod.rar");
            Run(rar, $"a -r -ep1 -s \"{archive}\" \"{Path.Combine(source, "*")}\"");
            RoundTrip("rar-solid", archive);
        }
        else Console.WriteLine("  skip  WinRAR not installed – RAR round trip not run");
    }

    // ------------------------------------------------------------------
    Section("Download: resume after a dropped connection, HTML detection");
    {
        var payload = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 123);
        var port = 38000 + Random.Shared.Next(1000);
        var prefix = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        var requests = new List<string>();
        var serverTask = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); } catch { break; }

                var path = context.Request.Url!.AbsolutePath;
                var range = context.Request.Headers["Range"];
                lock (requests) requests.Add($"{path} {range}");

                try
                {
                    if (path == "/page")
                    {
                        var bytes = Encoding.UTF8.GetBytes("<html><body>login</body></html>");
                        context.Response.ContentType = "text/html; charset=utf-8";
                        context.Response.OutputStream.Write(bytes);
                        context.Response.Close();
                    }
                    else if (path == "/missing")
                    {
                        context.Response.StatusCode = 404;
                        context.Response.Close();
                    }
                    else
                    {
                        long start = 0;
                        if (range != null && range.StartsWith("bytes="))
                        {
                            start = long.Parse(range.Substring(6).TrimEnd('-'));
                            context.Response.StatusCode = 206;
                            context.Response.AddHeader("Content-Range", $"bytes {start}-{payload.Length - 1}/{payload.Length}");
                        }

                        context.Response.AddHeader("Accept-Ranges", "bytes");
                        context.Response.AddHeader("ETag", "\"v1\"");
                        context.Response.ContentType = "application/octet-stream";
                        context.Response.ContentLength64 = payload.Length - start;

                        // The first two connections die after ~700 KB.
                        int requestNumber;
                        lock (requests) requestNumber = requests.Count(r => r.StartsWith("/file"));
                        var toSend = requestNumber <= 2 ? Math.Min(700 * 1024, payload.Length - start) : payload.Length - start;

                        context.Response.OutputStream.Write(payload, (int)start, (int)toSend);
                        context.Response.OutputStream.Flush();
                        if (requestNumber <= 2) context.Response.Abort();
                        else context.Response.Close();
                    }
                }
                catch
                {
                    // client went away
                }
            }
        });

        var target = Path.Combine(work, "dl", "file.bin");
        var sawReconnect = false;
        var progress = new SyncProgress<DownloadProgressInfo>(p => { if (p.IsReconnecting) sawReconnect = true; });

        var size = await DownloadService.Instance.DownloadAsync(prefix + "file", target, progress, null, null, CancellationToken.None);
        Check(size == payload.Length, "resumed download: reported size");
        Check(File.ReadAllBytes(target).AsSpan().SequenceEqual(payload), "resumed download: bytes identical");
        Check(sawReconnect, "progress reported a reconnect");
        lock (requests) Check(requests.Count(r => r.Contains("bytes=")) >= 2, "Range requests were used");

        try
        {
            await DownloadService.Instance.DownloadAsync(prefix + "page", target, null, null, null, CancellationToken.None);
            Check(false, "html page rejected");
        }
        catch (DownloadException ex) { Check(ex.Error == DownloadError.NotAFile, "html page → NotAFile"); }

        try
        {
            await DownloadService.Instance.DownloadAsync(prefix + "missing", target, null, null, null, CancellationToken.None);
            Check(false, "404 rejected");
        }
        catch (DownloadException ex) { Check(ex.Error == DownloadError.Http && ex.StatusCode == HttpStatusCode.NotFound, "404 → Http error"); }

        // pause + speed limit
        lock (requests) requests.AddRange(new[] { "/file x", "/file x" }); // make the server stop dropping connections
        var pause = new PauseSwitch { IsPaused = true };
        var sw = Stopwatch.StartNew();
        var paused = DownloadService.Instance.DownloadAsync(prefix + "file", target, null, pause, () => 4L * 1024 * 1024, CancellationToken.None);
        await Task.Delay(700);
        Check(!paused.IsCompleted, "paused download does not finish");
        pause.IsPaused = false;
        await paused;
        Check(File.ReadAllBytes(target).AsSpan().SequenceEqual(payload), "paused + limited download: bytes identical");
        Check(sw.Elapsed.TotalSeconds >= 1.2, $"speed limit slowed the transfer ({sw.Elapsed.TotalSeconds:0.0}s for 3 MB at 4 MB/s after 0.7s pause)");

        using var cts = new CancellationTokenSource();
        var cancelPause = new PauseSwitch { IsPaused = true };
        var toCancel = DownloadService.Instance.DownloadAsync(prefix + "file", target, null, cancelPause, null, cts.Token);
        await Task.Delay(300);
        cts.Cancel();
        try { await toCancel; Check(false, "cancel throws"); }
        catch (OperationCanceledException) { Check(!File.Exists(target), "cancel: partial file deleted"); }

        listener.Stop();

        Check(DownloadService.TryGetGoogleDriveId(new Uri("https://drive.google.com/file/d/1LAhjjEBJBhizuq5GVeJusQfTyKOGCTib/view?usp=sharing")) == "1LAhjjEBJBhizuq5GVeJusQfTyKOGCTib", "drive id from /file/d/ link");
        Check(DownloadService.TryGetGoogleDriveId(new Uri("https://drive.usercontent.google.com/download?id=1LAhjjEBJBhizuq5GVeJusQfTyKOGCTib&export=download")) == "1LAhjjEBJBhizuq5GVeJusQfTyKOGCTib", "drive id from usercontent link");
        var formUrl = DownloadService.TryBuildDriveConfirmUrl(
            "<form id=\"download-form\" action=\"https://drive.usercontent.google.com/download\" method=\"get\">" +
            "<input type=\"hidden\" name=\"id\" value=\"ABC\"><input type=\"hidden\" name=\"confirm\" value=\"t\"><input type=\"hidden\" name=\"uuid\" value=\"u-1\"></form>");
        Check(formUrl == "https://drive.usercontent.google.com/download?id=ABC&confirm=t&uuid=u-1", "drive confirm form replayed");
    }

    // ------------------------------------------------------------------
    Section("FPS presets on settings.xml");
    {
        var docs = Path.Combine(work, "docs");
        var settings = Path.Combine(docs, "Rockstar Games", "GTA V", "settings.xml");
        var original =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<Settings>\r\n  <version value=\"27\" />\r\n  <graphics>\r\n" +
            "    <Tessellation value=\"3\" />\r\n    <ShadowQuality value=\"3\" />\r\n    <MSAA value=\"4\" />\r\n" +
            "    <GrassQuality value=\"3\" />\r\n    <FXAA_Enabled value=\"false\" />\r\n    <DoF value=\"true\" />\r\n  </graphics>\r\n" +
            "  <video>\r\n    <VSync value=\"1\" />\r\n    <ScreenWidth value=\"2560\" />\r\n  </video>\r\n</Settings>\r\n";
        Write(settings, original);

        var optimizer = new FpsOptimizerService(docs);
        var result = optimizer.Apply(FpsPreset.MaxFps);
        var text = Read(settings);
        Check(result.FilesChanged == 1 && result.ValuesChanged == 7, $"max fps: 7 values changed (got {result.ValuesChanged})");
        Check(text.Contains("<MSAA value=\"0\" />") && text.Contains("<VSync value=\"0\" />") && text.Contains("<ScreenWidth value=\"2560\" />"),
            "values rewritten, unrelated values untouched");
        Check(optimizer.HasBackup(), "original saved");

        optimizer.Apply(FpsPreset.Balanced);
        Check(Read(settings + ".redux-original") == original, "second preset did not overwrite the saved original");

        Check(optimizer.Restore() == 1 && Read(settings) == original && !optimizer.HasBackup(), "restore brings the exact original back");
    }

    // ------------------------------------------------------------------
    Section("Custom FPS preset");
    {
        var docs = Path.Combine(work, "docs-custom");
        var settings = Path.Combine(docs, "Rockstar Games", "GTA V", "settings.xml");
        var original =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<Settings>\r\n  <graphics>\r\n" +
            "    <ShadowQuality value=\"3\" />\r\n    <MSAA value=\"4\" />\r\n    <MSAAFragments value=\"4\" />\r\n" +
            "    <CityDensity value=\"0.900000\" />\r\n    <PedVarietyMultiplier value=\"1.000000\" />\r\n" +
            "    <GrassQuality value=\"3\" />\r\n  </graphics>\r\n  <video>\r\n    <ScreenWidth value=\"1920\" />\r\n  </video>\r\n</Settings>\r\n";
        Write(settings, original);

        var optimizer = new FpsOptimizerService(docs);
        var current = optimizer.ReadCurrent();
        Check(current["MSAA"] == "4" && current["CityDensity"] == "0.900000" && !current.ContainsKey("ScreenWidth"), "current values read from settings.xml");

        var density = FpsOptimizerService.CustomOptions.First(o => o.Key == "CityDensity");
        Check(FpsOptimizerService.IndexOfValue(density, "0.900000", 0) == 4, "0.9 snaps to the nearest step (100%)");
        Check(FpsOptimizerService.IndexOfValue(density, "garbage", 2) == 2, "unreadable value falls back");

        var expanded = FpsOptimizerService.ExpandCustom(new Dictionary<string, string>
        {
            ["MSAA"] = "0", ["CityDensity"] = "0.250000", ["ShadowQuality"] = "99", ["Unknown"] = "1"
        });
        Check(expanded["PedVarietyMultiplier"] == "0.250000" && expanded["MSAAFragments"] == "0", "linked values follow the option");
        Check(!expanded.ContainsKey("ShadowQuality") && !expanded.ContainsKey("Unknown"), "values outside the option's range are ignored");

        var result = optimizer.ApplyCustom(new Dictionary<string, string> { ["MSAA"] = "0", ["CityDensity"] = "0.250000", ["GrassQuality"] = "3" });
        var text = Read(settings);
        Check(text.Contains("<MSAA value=\"0\" />") && text.Contains("<MSAAFragments value=\"0\" />") &&
              text.Contains("<CityDensity value=\"0.250000\" />") && text.Contains("<PedVarietyMultiplier value=\"0.250000\" />"),
            "custom values written");
        Check(text.Contains("<ShadowQuality value=\"3\" />") && text.Contains("<ScreenWidth value=\"1920\" />"), "options that were not chosen stay as they were");
        Check(result.ValuesChanged == 4, $"only real changes are counted (got {result.ValuesChanged})");
        Check(optimizer.Restore() == 1 && Read(settings) == original, "restore brings the exact original back");
    }

    // ------------------------------------------------------------------
    Section("Repair after a game update");
    {
        var gta = NewGame("gta-repair");
        var zip = MakeZip("repair.zip",
            ("Pack/update/update.rpf", "MOD-UPDATE"),
            ("Pack/common.rpf", "MOD-COMMON"),
            ("Pack/x64/audio/sfx/WEAPONS_PLAYER.rpf", "MOD-WEAPONS"),
            ("Pack/reshade-shaders/a.fx", "MOD-FX"));
        var package = new InstalledPackage { Name = "Pack", Version = "1" };
        engine.Install(engine.Analyze(zip, gta), gta, package, null, CancellationToken.None);

        Check(engine.FilterForRepair(engine.Analyze(zip, gta), gta).Files.Count == 0, "healthy install: nothing to repair");

        // A game update rewrites one mod file, another one disappears.
        Write(Path.Combine(gta, "update", "update.rpf"), "GAME-UPDATE-V2");
        File.Delete(Path.Combine(gta, "reshade-shaders", "a.fx"));

        var health = engine.GetHealth(gta, engine.LoadManifest(gta)!);
        Check(health.Changed == 1 && health.Missing == 1, $"health: 1 changed, 1 missing (got {health.Changed}/{health.Missing})");

        var repair = engine.FilterForRepair(engine.Analyze(zip, gta), gta);
        Check(repair.Files.Count == 2, $"repair plan has only the 2 damaged files (got {repair.Files.Count})");

        engine.Install(repair, gta, package, null, CancellationToken.None, repair: true);
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "MOD-UPDATE" && Read(Path.Combine(gta, "reshade-shaders", "a.fx")) == "MOD-FX", "damaged files are back");
        Check(Read(Path.Combine(gta, "common.rpf")) == "MOD-COMMON", "healthy mod file untouched");

        var manifest = engine.LoadManifest(gta)!;
        Check(engine.GetHealth(gta, manifest).IsHealthy, "healthy after the repair");
        Check(manifest.Packages.Count == 1 && manifest.Files.Count == 4, $"manifest: still 1 package / 4 files (got {manifest.Packages.Count}/{manifest.Files.Count})");
        Check(manifest.AddedCount == 1 && manifest.ReplacedCount == 3, "added / replaced kinds are preserved");

        engine.Uninstall(gta, restoreChangedFiles: false, null);
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "GAME-UPDATE-V2", "the file from the game update is the new original");
        Check(Read(Path.Combine(gta, "common.rpf")) == "ORIGINAL-COMMON" && Read(Path.Combine(gta, "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf")) == "ORIGINAL-WEAPONS", "other originals restored");
        Check(!File.Exists(Path.Combine(gta, "reshade-shaders", "a.fx")) && !Directory.Exists(Path.Combine(gta, "reshade-shaders")), "added file and its folder removed");
    }

    // ------------------------------------------------------------------
    Section("Mod parts");
    {
        Check(ModParts.Classify("update\\update.rpf") == ModParts.Core && ModParts.Classify("common.rpf") == ModParts.Core, "rpf files are the core");
        Check(ModParts.Classify("x64\\audio\\sfx\\WEAPONS_PLAYER.rpf") == ModParts.Sounds && ModParts.Classify("update/x64/audio/a.rpf") == ModParts.Sounds, "audio folders are sounds");
        Check(ModParts.Classify("audio.rpf") == ModParts.Core, "a file merely named audio is not a sound folder");
        Check(ModParts.Classify("reshade-shaders\\Shaders\\a.fx") == ModParts.PostFx && ModParts.Classify("ReShade.ini") == ModParts.PostFx &&
              ModParts.Classify("dxgi.dll") == ModParts.PostFx && ModParts.Classify("enbseries\\enbeffect.fx") == ModParts.PostFx, "ReShade / ENB files");
        Check(ModParts.Classify("scripts\\a.dll") == ModParts.Scripts && ModParts.Classify("OpenIV.asi") == ModParts.Scripts && ModParts.Classify("dinput8.dll") == ModParts.Scripts, "scripts and plugins");
        Check(ModParts.Classify("commandline.txt") == ModParts.Launch, "launch options");

        var gta = NewGame("gta-parts");
        var zip = MakeZip("parts.zip",
            ("Pack/update/update.rpf", "MOD-UPDATE"),
            ("Pack/common.rpf", "MOD-COMMON"),
            ("Pack/x64/audio/sfx/WEAPONS_PLAYER.rpf", "MOD-WEAPONS"),
            ("Pack/reshade-shaders/a.fx", "MOD-FX"),
            ("Pack/ReShade.ini", "INI"),
            ("Pack/commandline.txt", "-borderless"));
        var plan = engine.Analyze(zip, gta);
        var parts = ModParts.Describe(plan);
        Check(string.Join(",", parts.Select(p => p.Id)) == "Core,Sounds,PostFx,Launch", $"parts in display order (got {string.Join(",", parts.Select(p => p.Id))})");
        Check(parts[0].FileCount == 2 && parts[2].FileCount == 2 && parts.Sum(p => p.Bytes) == plan.TotalBytes, "file counts and sizes add up");

        var partial = ModParts.Filter(plan, new[] { ModParts.Core, ModParts.Launch });
        Check(partial.Files.Count == 3 && partial.ReplaceCount == 2 && partial.NewCount == 1 && partial.TotalBytes < plan.TotalBytes, "filtered plan recalculates its counters");

        engine.Install(partial, gta, new InstalledPackage { Name = "Pack" }, null, CancellationToken.None);
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "MOD-UPDATE" && File.Exists(Path.Combine(gta, "commandline.txt")), "chosen parts installed");
        Check(Read(Path.Combine(gta, "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf")) == "ORIGINAL-WEAPONS" && !Directory.Exists(Path.Combine(gta, "reshade-shaders")) && !File.Exists(Path.Combine(gta, "ReShade.ini")), "left-out parts are not touched");
        Check(engine.FilterForRepair(engine.Analyze(zip, gta), gta).Files.Count == 0, "repair does not bring the left-out parts back");

        // ---- changing the parts of an installed mod
        var weapons = Path.Combine(gta, "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf");
        var before = engine.LoadManifest(gta)!;
        Check(string.Join(",", ModParts.PartsOf(before.Files.Select(f => f.Path))) == "Core,Launch", "installed parts are read from the manifest");

        var addSounds = ModParts.Filter(engine.Analyze(zip, gta), new[] { ModParts.Sounds, ModParts.PostFx });
        engine.Install(addSounds, gta, new InstalledPackage { Name = "Pack" }, null, CancellationToken.None, repair: true);
        var added = engine.LoadManifest(gta)!;
        Check(Read(weapons) == "MOD-WEAPONS" && File.Exists(Path.Combine(gta, "ReShade.ini")) && added.Files.Count == 6 && added.Packages.Count == 1,
            "a part is added to the installed mod without a new layer");
        Check(engine.GetHealth(gta, added).IsHealthy, "the mod is healthy after adding a part");

        var cut = engine.Uninstall(gta, restoreChangedFiles: false, null, f => ModParts.Classify(f.Path) is ModParts.Core or ModParts.PostFx);
        var left = engine.LoadManifest(gta);
        Check(cut.Restored == 2 && cut.Removed == 2 && cut.Failed == 0, $"only the chosen parts are taken out (restored {cut.Restored}, removed {cut.Removed})");
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "ORIGINAL-UPDATE" && Read(Path.Combine(gta, "common.rpf")) == "ORIGINAL-COMMON" &&
              !File.Exists(Path.Combine(gta, "ReShade.ini")) && !Directory.Exists(Path.Combine(gta, "reshade-shaders")), "their original files are back");
        Check(Read(weapons) == "MOD-WEAPONS" && File.Exists(Path.Combine(gta, "commandline.txt")), "the other parts stay installed");
        Check(left != null && left.Files.Count == 2 && left.Packages.Count == 1 && engine.GetHealth(gta, left).IsHealthy &&
              string.Join(",", ModParts.PartsOf(left.Files.Select(f => f.Path))) == "Sounds,Launch", "the manifest keeps tracking what is left");
        Check(!File.Exists(Path.Combine(ModInstallService.GetBackupFolder(gta), "update", "update.rpf")) &&
              File.Exists(Path.Combine(ModInstallService.GetBackupFolder(gta), "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf")), "only the backups still needed are kept");

        engine.Uninstall(gta, restoreChangedFiles: false, null);
        Check(Read(Path.Combine(gta, "update", "update.rpf")) == "ORIGINAL-UPDATE" && Read(weapons) == "ORIGINAL-WEAPONS" &&
              !File.Exists(Path.Combine(gta, "commandline.txt")) && engine.LoadManifest(gta) == null, "partial install is removed cleanly");
    }

    // ------------------------------------------------------------------
    Section("Gun pack: detection and mixing two mods");
    {
        Check(ModParts.Classify("update\\x64\\dlcpacks\\mpairraces\\dlc.rpf") == ModParts.Gunpack &&
              ModParts.Classify("update/x64/dlcpacks/patchday5ng/dlc1.rpf") == ModParts.Gunpack, "dlcpacks are the gun pack");
        Check(ModParts.Classify("update\\update.rpf") == ModParts.Core && ModParts.Classify("x64\\audio\\sfx\\dlcpacks.rpf") == ModParts.Sounds, "update.rpf and audio stay what they were");
        Check(string.Join(",", ModParts.Tags(new[] { "update\\update.rpf", "x64\\audio\\sfx\\RESIDENT.rpf", "x64\\metadata.dat" })) == "redux,sounds", "tags: Redux with sounds");
        Check(string.Join(",", ModParts.Tags(new[] { "update\\x64\\dlcpacks\\mpxmas_604490\\dlc.rpf", "readme.txt" })) == "gunpack", "tags: a pure gun pack");
        Check(string.Join(",", ModParts.Tags(new[] { "common.rpf", "update\\x64\\dlcpacks\\a\\dlc.rpf", "x64\\audio\\occlusion.rpf" })) == "redux,gunpack,sounds", "tags: everything");

        // archives packed without the path from the game folder
        var bare = ModLayout.DetectRoot(new[] { "GunPack/mpairraces/dlc.rpf", "GunPack/patchday5ng/dlc1.rpf", "GunPack/readme.txt" });
        Check(bare.LooksLikeGtaMod && bare.Prefix == "GunPack" && bare.Target == "update\\x64\\dlcpacks" &&
              ModLayout.MapToRelativePath("GunPack/patchday5ng/dlc1.rpf", bare.Prefix, out _, bare.Target) == "update\\x64\\dlcpacks\\patchday5ng\\dlc1.rpf",
            "bare pack folders go to update\\x64\\dlcpacks");
        var short1 = ModLayout.DetectRoot(new[] { "dlcpacks/mpxmas_604490/dlc.rpf" });
        Check(short1.Prefix == "" && short1.Target == "update\\x64" && ModLayout.MapToRelativePath("dlcpacks/mpxmas_604490/dlc.rpf", "", out _, short1.Target) == "update\\x64\\dlcpacks\\mpxmas_604490\\dlc.rpf",
            "a 'dlcpacks' folder goes to update\\x64");
        var sfx = ModLayout.DetectRoot(new[] { "My sounds/sfx/WEAPONS_PLAYER.rpf", "My sounds/sfx/RESIDENT.rpf" });
        Check(sfx.Prefix == "My sounds" && sfx.Target == "x64\\audio" && ModLayout.DetectRoot(new[] { "audio/sfx/RESIDENT.rpf" }).Target == "x64", "sound packs: 'sfx' and 'audio' folders");
        var full = ModLayout.DetectRoot(new[] { "Pack/update/x64/dlcpacks/mpairraces/dlc.rpf", "Pack/x64/audio/sfx/RESIDENT.rpf" });
        Check(full.Prefix == "Pack" && full.Target == "", "a full path is left alone");
        Check(!ModLayout.DetectRoot(new[] { "photos/a.jpg", "photos/b.jpg" }).LooksLikeGtaMod, "unrelated archives are still not mods");
        Check(!ModLayout.DetectRoot(new[] { "App/app.exe", "App/audio/click.wav" }).LooksLikeGtaMod &&
              !ModLayout.DetectRoot(new[] { "x/sfx/a.wav" }).LooksLikeGtaMod &&
              !ModLayout.DetectRoot(new[] { "Docs/dlcpacks/list.txt" }).LooksLikeGtaMod, "an 'audio' folder without game archives is not a sound pack");
        var both = ModLayout.DetectRoot(new[] { "Pack/mpx/dlc.rpf", "Pack/sfx/WEAPONS_PLAYER.rpf" });
        Check(ModLayout.MapToRelativePath("Pack/mpx/dlc.rpf", both.Prefix, out _, both.Target) == "update\\x64\\dlcpacks\\mpx\\dlc.rpf" &&
              ModLayout.MapToRelativePath("Pack/sfx/WEAPONS_PLAYER.rpf", both.Prefix, out _, both.Target) == "x64\\audio\\sfx\\WEAPONS_PLAYER.rpf",
            "a gun pack and sounds in one shorthand archive each go to their own place");
        Check(string.Join(",", ModParts.PartsThatCount(new[] { "update\\x64\\dlcpacks\\p\\dlc.rpf", "Screenshots\\1.jpg" })) == "Gunpack" &&
              ModParts.PartsThatCount(new[] { "update\\update.rpf" }).Contains(ModParts.Core), "a stray file next to a gun pack does not pass for a Redux");

        var gunOnly = MakeZip("gun-only.zip", ("GunPack/mpairraces/dlc.rpf", "GUN-RACES"), ("GunPack/patchday5ng/dlc1.rpf", "GUN-PATCH"), ("GunPack/readme.txt", "hi"));
        var gunGame = NewGame("gta-gunonly");
        var gunPlan = engine.Analyze(gunOnly, gunGame);
        Check(gunPlan.LooksLikeGtaMod && gunPlan.Files.Count == 2 && gunPlan.Files.All(f => f.RelativePath.StartsWith("update\\x64\\dlcpacks\\")) &&
              string.Join(",", ModParts.Tags(gunPlan.Files.Select(f => f.RelativePath))) == "gunpack", "a pure gun pack archive is recognised");
        engine.Install(gunPlan, gunGame, new InstalledPackage { Name = "Guns" }, null, CancellationToken.None);
        Check(Read(Path.Combine(gunGame, "update", "x64", "dlcpacks", "mpairraces", "dlc.rpf")) == "GUN-RACES" && !File.Exists(Path.Combine(gunGame, "mpairraces", "dlc.rpf")), "and lands in the right folder");
        Check(engine.Analyze(gunOnly, gunGame, gunPlan.RootPrefix).Files.All(f => f.RelativePath.StartsWith("update\\x64\\dlcpacks\\")), "re-analysing with the same root keeps the target");
        engine.Uninstall(gunGame, false, null);
        Check(!Directory.Exists(Path.Combine(gunGame, "update", "x64")), "removing it leaves no empty folders");

        var gta = NewGame("gta-mix");
        Write(Path.Combine(gta, "update", "x64", "dlcpacks", "mpxmas", "dlc.rpf"), "ORIGINAL-XMAS");
        var pack = (string name) => Path.Combine(gta, "update", "x64", "dlcpacks", name, "dlc.rpf");
        var update = Path.Combine(gta, "update", "update.rpf");
        var weapons = Path.Combine(gta, "x64", "audio", "sfx", "WEAPONS_PLAYER.rpf");

        var alpha = MakeZip("mix-alpha.zip",
            ("A/update/update.rpf", "ALPHA-UPDATE"),
            ("A/update/x64/dlcpacks/mpxmas/dlc.rpf", "ALPHA-XMAS"),
            ("A/update/x64/dlcpacks/mpairraces/dlc.rpf", "ALPHA-RACES"),
            ("A/x64/audio/sfx/WEAPONS_PLAYER.rpf", "ALPHA-WEAPONS"));
        var beta = MakeZip("mix-beta.zip",
            ("B/update/update.rpf", "BETA-UPDATE"),
            ("B/update/x64/dlcpacks/mpxmas/dlc.rpf", "BETA-XMAS"),
            ("B/update/x64/dlcpacks/patchday5ng/dlc1.rpf", "BETA-PATCH"));

        var planA = engine.Analyze(alpha, gta);
        Check(string.Join(",", ModParts.Describe(planA).Select(p => p.Id)) == "Core,Gunpack,Sounds", "the archive is split into Redux, gun pack and sounds");
        engine.Install(planA, gta, new InstalledPackage { Name = "Alpha" }, null, CancellationToken.None);

        // Beta's gun pack on top of Alpha: install the part, then take out what Alpha had in it.
        var planB = ModParts.Filter(engine.Analyze(beta, gta), new[] { ModParts.Gunpack });
        engine.Install(planB, gta, new InstalledPackage { Name = "Beta" }, null, CancellationToken.None);
        var incoming = new HashSet<string>(planB.Files.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase);
        engine.Uninstall(gta, false, null, f => ModParts.Classify(f.Path) == ModParts.Gunpack && !incoming.Contains(f.Path));

        var mixed = engine.LoadManifest(gta)!;
        Check(Read(update) == "ALPHA-UPDATE" && Read(weapons) == "ALPHA-WEAPONS", "Redux and sounds stay from the first mod");
        Check(Read(pack("mpxmas")) == "BETA-XMAS" && Read(pack("patchday5ng").Replace("dlc.rpf", "dlc1.rpf")) == "BETA-PATCH" && !File.Exists(pack("mpairraces")),
            "the gun pack is the second mod's, nothing of the first one's is left in it");
        Check(mixed.Files.Count == 4 && mixed.Packages.Count == 2 && engine.GetHealth(gta, mixed).IsHealthy, "both mods are tracked, the install is healthy");
        Check(mixed.Files.Where(f => ModParts.Classify(f.Path) == ModParts.Gunpack).All(f => f.Owner == "Beta") &&
              mixed.Files.Where(f => ModParts.Classify(f.Path) != ModParts.Gunpack).All(f => f.Owner == "Alpha"), "every file remembers the mod it came from");
        Check(File.Exists(Path.Combine(ModInstallService.GetBackupFolder(gta), "update", "x64", "dlcpacks", "mpxmas", "dlc.rpf")), "the game's original pack is still in the backup");

        // repair looks only at the damaged mod's own files
        File.WriteAllText(pack("mpxmas"), "overwritten by a game update, longer than before");
        Check(engine.FindDamagedOwner(gta) == "Beta", "the damaged mod is found by its files");
        Check(engine.FilterForRepair(engine.Analyze(alpha, gta), gta, "Alpha").Files.Count == 0, "the other mod's archive is not used to repair it");
        var fix = engine.FilterForRepair(engine.Analyze(beta, gta), gta, "Beta");
        Check(fix.Files.Count == 1, "only the damaged file is repaired");
        engine.Install(fix, gta, new InstalledPackage { Name = "Beta" }, null, CancellationToken.None, repair: true);
        Check(Read(pack("mpxmas")) == "BETA-XMAS" && engine.FindDamagedOwner(gta) == null, "repaired from the right archive");

        // taking the second mod's part out forgets that mod
        engine.Uninstall(gta, false, null, f => f.Owner == "Beta");
        var alone = engine.LoadManifest(gta)!;
        Check(alone.Packages.Count == 1 && alone.LatestPackage!.Name == "Alpha" && alone.Files.Count == 2 && !File.Exists(pack("patchday5ng").Replace("dlc.rpf", "dlc1.rpf")),
            "a mod without files left is forgotten");

        // installing the same mod again does not add a second layer
        engine.Install(engine.Analyze(alpha, gta), gta, new InstalledPackage { Name = "Alpha" }, null, CancellationToken.None);
        Check(engine.LoadManifest(gta)!.Packages.Count == 1 && Read(pack("mpairraces")) == "ALPHA-RACES", "re-installing a mod keeps a single entry for it");

        engine.Uninstall(gta, restoreChangedFiles: true, null);
        // the pack a "game update" replaced above is the new original, not the stale one saved at install time
        Check(Read(update) == "ORIGINAL-UPDATE" && Read(pack("mpxmas")).StartsWith("overwritten by a game update") && Read(weapons) == "ORIGINAL-WEAPONS" &&
              !Directory.Exists(Path.Combine(gta, "update", "x64", "dlcpacks", "mpairraces")) && engine.LoadManifest(gta) == null, "everything is removed and the originals are back");

        // a manifest written by an older version has no owners
        engine.Install(engine.Analyze(alpha, gta), gta, new InstalledPackage { Name = "Alpha" }, null, CancellationToken.None);
        var manifestPath = Path.Combine(ModInstallService.GetStateFolder(gta), "manifest.json");
        File.WriteAllText(manifestPath, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(manifestPath), "\"Owner\": \"Alpha\"", "\"Owner\": null"));
        var legacy = engine.LoadManifest(gta)!;
        Check(legacy.Files.All(f => f.Owner == null && legacy.OwnerOf(f) == "Alpha"), "files of an old manifest belong to the installed mod");
        Check(engine.FilterForRepair(engine.Analyze(alpha, gta), gta, "Alpha").Files.Count == 0 && engine.FindDamagedOwner(gta) == null, "an old manifest still works with repair");

        // another mod on top of it: the old files stay with the old mod
        engine.Install(ModParts.Filter(engine.Analyze(beta, gta), new[] { ModParts.Gunpack }), gta, new InstalledPackage { Name = "Beta" }, null, CancellationToken.None);
        var adopted = engine.LoadManifest(gta)!;
        Check(adopted.Packages.Count == 2 && adopted.Files.All(f => f.Owner != null) && adopted.DisplayName == "Alpha + Beta" &&
              adopted.Files.Where(f => ModParts.Classify(f.Path) != ModParts.Gunpack).All(f => f.Owner == "Alpha") &&
              adopted.Files.Single(f => f.Path.EndsWith("mpairraces\\dlc.rpf")).Owner == "Alpha" &&
              adopted.Files.Single(f => f.Path.EndsWith("mpxmas\\dlc.rpf")).Owner == "Beta", "files of an old manifest stay with their mod when another one is installed on top");
        File.WriteAllText(update, "a game update, longer than the mod file");
        Check(engine.FindDamagedOwner(gta) == "Alpha" && engine.FilterForRepair(engine.Analyze(alpha, gta), gta, "Alpha").Files.Count == 1, "and it is still repaired from its own archive");

        // a mod installed over a file the game has updated: that file is the original worth keeping
        engine.Install(engine.Analyze(alpha, gta), gta, new InstalledPackage { Name = "Alpha" }, null, CancellationToken.None);
        engine.Uninstall(gta, false, null);
        Check(Read(update).StartsWith("a game update"), "installing over a game-updated file keeps the updated original");
        engine.Install(engine.Analyze(alpha, gta), gta, new InstalledPackage { Name = "Alpha" }, null, CancellationToken.None);
        engine.Uninstall(gta, false, null);
    }

    // ------------------------------------------------------------------
    Section("Download queue");
    {
        var folder = Path.Combine(work, "queue-library");
        var library = new LibraryService(folder);
        var sources = new Dictionary<string, string>
        {
            ["https://example.com/q1.zip"] = MakeZip("q1.zip", ("update/update.rpf", "Q1")),
            ["https://example.com/q2.zip"] = MakeZip("q2.zip", ("update/update.rpf", "Q2-LONGER"))
        };
        var notArchive = Path.Combine(work, "q-page.html");
        File.WriteAllText(notArchive, "<html>not an archive</html>");
        sources["https://example.com/page"] = notArchive;

        var order = new List<string>();
        var running = 0;
        var overlapped = false;
        var queue = new DownloadQueueService(library, async (url, file, progress, token) =>
        {
            if (Interlocked.Increment(ref running) > 1) overlapped = true;
            try
            {
                order.Add(Path.GetFileName(url));
                await Task.Delay(30, token);
                if (!sources.TryGetValue(url, out var source)) throw new IOException("offline");
                File.Copy(source, file, overwrite: true);
                progress.Report(new DownloadProgressInfo { BytesReceived = 10, TotalBytes = 10 });
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        });

        Check(queue.Enqueue("Empty", null, "  ") == EnqueueResult.NoLink, "an entry without a link is refused");
        Check(queue.Enqueue("Q1", "1.0", "https://example.com/q1.zip") == EnqueueResult.Added, "first archive queued");
        Check(queue.Enqueue("Q1 again", null, "https://EXAMPLE.com/q1.zip") == EnqueueResult.AlreadyQueued, "the same link is not queued twice");
        Check(queue.Enqueue("Broken", null, "https://example.com/missing.zip") == EnqueueResult.Added &&
              queue.Enqueue("Page", null, "https://example.com/page") == EnqueueResult.Added &&
              queue.Enqueue("Q2", null, "https://example.com/q2.zip") == EnqueueResult.Added, "more archives queued behind it");

        var skipped = queue.Items.First(i => i.Name == "Page");
        Check(queue.PendingCount == 4, "four downloads pending");
        queue.Idle.Wait(TimeSpan.FromSeconds(20));

        Check(!overlapped && string.Join(" ", order) == "q1.zip missing.zip page q2.zip", $"downloads run one at a time, in order ({string.Join(" ", order)})");
        Check(library.Entries.Count == 2 && library.Find("https://example.com/q1.zip")?.Version == "1.0" && library.Find("https://example.com/q2.zip") != null,
            "finished archives are in the library");
        Check(string.Join(",", library.Find("https://example.com/q1.zip")!.Contents ?? new()) == "redux" &&
              string.Join(",", new LibraryService(folder).Find("https://example.com/q1.zip")!.Contents ?? new()) == "redux", "the library remembers what is inside an archive");
        Check(queue.Items.Single(i => i.Name == "Q1").State == QueueState.Done && queue.Items.Single(i => i.Name == "Broken").State == QueueState.Failed,
            "a failed download does not stop the queue");
        Check(skipped.State == QueueState.Failed && library.Find("https://example.com/page") == null, "a file that is not an archive is not kept");
        Check(!Directory.Exists(Path.Combine(folder, "_queue")) || !Directory.EnumerateFiles(Path.Combine(folder, "_queue")).Any(), "no temporary files are left");
        Check(queue.PendingCount == 0 && queue.Enqueue("Q1", null, "https://example.com/q1.zip") == EnqueueResult.AlreadyInLibrary, "an archive already in the library is not downloaded again");

        sources["https://example.com/missing.zip"] = MakeZip("q3.zip", ("update/update.rpf", "Q3"));
        Check(queue.Enqueue("Broken", null, "https://example.com/missing.zip") == EnqueueResult.Added && queue.Items.Count(i => i.Name == "Broken") == 1, "retrying replaces the failed row");
        queue.Idle.Wait(TimeSpan.FromSeconds(20));
        Check(library.Entries.Count == 3, "the retry succeeds");

        queue.ClearFinished();
        Check(queue.Items.Count == 0, "finished rows can be cleared");

        // cancelling: the one being downloaded and one that is still waiting
        var gate = new TaskCompletionSource();
        var slow = new DownloadQueueService(library, async (url, file, progress, token) =>
        {
            await gate.Task.WaitAsync(token);
            File.Copy(sources["https://example.com/q1.zip"], file, overwrite: true);
        });
        slow.Enqueue("Slow A", null, "https://example.com/slow-a.zip");
        slow.Enqueue("Slow B", null, "https://example.com/slow-b.zip");
        slow.Enqueue("Slow C", null, "https://example.com/slow-c.zip");
        SpinWait.SpinUntil(() => slow.Items[0].State == QueueState.Downloading, 5000);
        slow.Remove(slow.Items[1]);
        slow.Remove(slow.Items[0]);
        gate.SetResult();
        slow.Idle.Wait(TimeSpan.FromSeconds(20));
        Check(slow.Items.Count == 1 && slow.Items[0].Name == "Slow C" && slow.Items[0].State == QueueState.Done, "cancelled downloads are dropped, the rest continue");
        Check(library.Find("https://example.com/slow-a.zip") == null && library.Find("https://example.com/slow-b.zip") == null && library.Find("https://example.com/slow-c.zip") != null,
            "only the archive that was not cancelled is kept");
    }

    // ------------------------------------------------------------------
    Section("Archive library");
    {
        var folder = Path.Combine(work, "library");
        var library = new LibraryService(folder);
        Check(library.Entries.Count == 0 && library.Find("https://example.com/a.zip") == null, "empty library");

        var first = MakeZip("lib-a.zip", ("update/update.rpf", "A"));
        var entry = library.Add(first, "Redux: A/B?", "1.0", "https://example.com/a.zip", "zip");
        Check(entry != null && !File.Exists(first) && File.Exists(library.GetPath(entry!)), "archive moved into the library");
        Check(Path.GetDirectoryName(library.GetPath(entry!)) == folder && entry!.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "file name is safe");
        Check(library.Find("https://EXAMPLE.com/a.zip")?.Id == entry.Id, "found by its source");

        var second = MakeZip("lib-a2.zip", ("update/update.rpf", "A-NEWER-VERSION"));
        var newer = library.Add(second, "Redux A", "1.1", "https://example.com/a.zip", "zip");
        Check(library.Entries.Count == 1 && library.Entries[0].Version == "1.1" && !File.Exists(library.GetPath(entry)), "a newer download replaces the older one");

        var other = library.Add(MakeZip("lib-b.zip", ("update/update.rpf", "B")), "Redux B", null, "https://example.com/b.zip", "zip");
        var reloaded = new LibraryService(folder);
        Check(reloaded.Entries.Count == 2 && reloaded.TotalBytes == library.TotalBytes && reloaded.TotalBytes > 0, "index survives a restart");

        File.Delete(library.GetPath(other!));
        Check(reloaded.Entries.Count == 1 && reloaded.Find("https://example.com/b.zip") == null, "an entry whose file is gone is not offered");

        library.Remove(newer!);
        Check(library.Entries.Count == 0 && !File.Exists(library.GetPath(newer!)), "remove deletes the archive");

        library.Add(MakeZip("lib-c.zip", ("update/update.rpf", "C")), "Redux C", "2", "https://example.com/c.zip", "zip");
        Check(library.Clear() > 0 && library.Entries.Count == 0, "clear frees the space");
    }

    // ------------------------------------------------------------------
    Section("Shader cache cleaner");
    {
        var root = Path.Combine(work, "localappdata");
        var locked = Path.Combine(root, "NVIDIA", "DXCache", "busy.bin");
        Write(Path.Combine(root, "D3DSCache", "abc", "x.bin"), "12345");
        Write(locked, "1234567890");
        Write(Path.Combine(root, "NVIDIA", "Other", "keep.txt"), "keep");
        Write(Path.Combine(root, "Programs", "app.exe"), "keep");
        File.SetAttributes(Path.Combine(root, "D3DSCache", "abc", "x.bin"), FileAttributes.ReadOnly);

        var cache = new GameCacheService(root);
        var scan = cache.Scan();
        Check(scan.Files == 2 && scan.Bytes == 15 && scan.Folders.Count == 2, $"scan: 2 files / 15 bytes (got {scan.Files}/{scan.Bytes})");

        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var partial = cache.Clean();
            Check(partial.Deleted == 1 && partial.Skipped == 1 && partial.FreedBytes == 5, "a file in use is skipped, the rest is deleted");
        }

        var rest = cache.Clean();
        Check(rest.Deleted == 1 && rest.Skipped == 0 && cache.Scan().Files == 0, "second pass removes the released file");
        Check(File.Exists(Path.Combine(root, "NVIDIA", "Other", "keep.txt")) && File.Exists(Path.Combine(root, "Programs", "app.exe")), "nothing outside the cache folders is touched");
        Check(new GameCacheService(Path.Combine(work, "no-such-root")).Scan().Files == 0, "missing folders are fine");
    }

    // ------------------------------------------------------------------
    Section("GTA V detection on this PC (informational)");
    {
        var gtaService = new GtaVService();
        var found = gtaService.FindInstallations();
        Console.WriteLine($"  info  found {found.Count} real installation(s)");
        Check(gtaService.IsValidGtaVInstallation(Path.Combine(work, "gta1")), "fake folder with GTA5.exe is valid");
        Check(!gtaService.IsValidGtaVInstallation(Path.Combine(work, "nope")), "missing folder is invalid");
    }
}
finally
{
    try
    {
        foreach (var file in Directory.GetFiles(work, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(work, true);
    }
    catch { /* temp folder – ignore */ }
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static void Run(string exe, string arguments)
{
    using var process = Process.Start(new ProcessStartInfo(exe, arguments)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    })!;
    process.StandardOutput.ReadToEnd();
    process.WaitForExit();
}

/// <summary>IProgress that calls back on the reporting thread (Progress&lt;T&gt; would post to the thread pool).</summary>
internal sealed class SyncProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public SyncProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}
