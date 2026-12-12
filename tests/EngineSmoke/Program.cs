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
