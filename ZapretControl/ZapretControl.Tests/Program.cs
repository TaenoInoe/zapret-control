using System.Text;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using ZapretControl.Core.Models;
using ZapretControl.Core.Services;

Console.OutputEncoding = Encoding.UTF8;
var paths = new AppPaths();
paths.EnsureDirectories();
var log = new LogService(paths.LogsDir);
var provisioner = new EngineProvisioner(paths, log);
provisioner.EnsureInstalled();
var catalog = new EngineCatalog(provisioner);
var store = new SettingsStore(paths, log);
var bypass = new BypassController(paths, log, store, provisioner, catalog);
var probe = new TargetProbeService();

string mode = args.Length > 0 ? args[0] : "args";
switch (mode)
{
    case "args":
    {
        int failed = 0;
        foreach (var engine in bypass.Engines)
        {
            Console.WriteLine($"ENGINE {engine.Id}: available={engine.IsAvailable} root={engine.RootPath} exe={engine.ExecutablePath}");
            var strategies = catalog.Scan(bypass.Settings.ActiveEngineId, bypass.Settings.ActiveStrategy).Where(s => s.EngineId == engine.Id).ToList();
            Console.WriteLine($"  strategies={strategies.Count}: " + string.Join(" | ", strategies.Select(s => s.FileName)));
            foreach (var s in strategies)
            {
                try
                {
                    var (exe, cmdArgs) = CommandBuilder.Build(s, engine);
                    if (cmdArgs.Contains("%") || !File.Exists(exe)) { Console.WriteLine("  FAIL vars/exe: " + s.FileName); failed++; }
                    if (s.FileName is "general (AUTO-BEST-2).bat" or "general (ALT7).bat" or "general (MY-BEST).bat" or "general.bat")
                    {
                        Console.WriteLine($"  OK {s.FileName}: args={cmdArgs.Length} profiles={s.ProfileCount} tags={string.Join(',', s.Tags)}");
                        Console.WriteLine("     " + (cmdArgs.Length > 380 ? cmdArgs[..380] + "…" : cmdArgs));
                    }
                }
                catch (Exception ex) { Console.WriteLine("  FAIL " + s.FileName + ": " + ex.Message); failed++; }
            }
        }
        Console.WriteLine($"Service status: installed={bypass.GetStatus().ServiceInstalled} running={bypass.GetStatus().Running} state={bypass.GetStatus().ServiceState}");
        Console.WriteLine(failed == 0 ? "ARGS_TEST_OK" : $"ARGS_TEST_FAILED {failed}");
        return failed == 0 ? 0 : 1;
    }
    case "modern-service":
    case "service-test":
    {
        var settings = bypass.Settings;
        var previous = bypass.ResolveActive().Strategy;
        var modern = bypass.Engines.First(e => e.Kind == EngineKind.Modern);
        var classic = bypass.Engines.First(e => e.Kind == EngineKind.Classic);
        var all = bypass.ScanStrategies();
        var candidate = all.FirstOrDefault(s => s.EngineId == modern.Id && s.FileName == "general (ALT7).bat")
            ?? all.First(s => s.EngineId == modern.Id);
        Console.WriteLine($"TEST modern service: {candidate.FileName} root={modern.RootPath}");
        var r = await bypass.StartAsync(candidate, persist: false, autoStart: true);
        Console.WriteLine($"start ok={r.Ok} msg={r.Message}");
        var st = bypass.GetStatus();
        Console.WriteLine($"status running={st.Running} serviceRunning={st.ServiceRunning} state={st.ServiceState} auto={st.ServiceAuto} managed={st.IsManagedByUs} procs={string.Join(',', st.EngineProcesses)} tag={st.StrategyTag}");
        var report = await new DiagnosticsService(probe).RunAsync(settings.Targets, 5000);
        Console.WriteLine($"probe {report.Score}/{report.MaxScore}: " + string.Join(" | ", report.Outcomes.Select(o => $"{o.Title}={(o.Ok ? "OK" : "FAIL " + o.Stage + " " + o.Detail)}")));
        int pass = r.Ok && st.Running && st.ServiceRunning && st.ServiceAuto && st.IsManagedByUs && report.Score >= 6 ? 0 : 1;
        if (previous is not null)
        {
            Console.WriteLine("Restoring previous working strategy: " + previous.FileName);
            var back = await bypass.StartAsync(previous, persist: false, autoStart: true);
            var bst = bypass.GetStatus();
            Console.WriteLine($"restore ok={back.Ok} running={bst.Running} auto={bst.ServiceAuto} tag={bst.StrategyTag}");
            if (!back.Ok) pass = 1;
        }
        Console.WriteLine(pass == 0 ? "MODERN_SERVICE_TEST_OK" : "MODERN_SERVICE_TEST_FAILED");
        return pass;
    }
    case "dns-test":
    {
        var settings = bypass.Settings;
        var before = await new DnsService(log).QueryStatusAsync(settings.DnsPreset);
        Console.WriteLine("BEFORE adapters=" + string.Join("; ", before.Adapters.Select(a => $"{a.Name}:{a.ServersText}:static={a.IsStatic}")) + $" doh={before.DohMode} managed={before.IsManagedOnPc}");
        string preset = args.Length > 1 ? args[1] : "google-cloudflare";
        var dns = new DnsService(log);
        var apply = await dns.ApplyPresetAsync(preset, settings, store);
        var after = await dns.QueryStatusAsync(preset);
        Console.WriteLine($"APPLY ok={apply.Ok} msg={apply.Message}");
        Console.WriteLine("AFTER adapters=" + string.Join("; ", after.Adapters.Select(a => $"{a.Name}:{a.ServersText}:static={a.IsStatic}")) + $" doh={after.DohMode} managed={after.IsManagedOnPc} matches={after.MatchesPreset}");
        IReadOnlyList<System.Net.IPAddress>? resolved = null;
        try { resolved = await System.Net.Dns.GetHostAddressesAsync("www.youtube.com"); } catch (Exception ex) { Console.WriteLine("DNS resolve error: " + ex.Message); }
        Console.WriteLine("RESOLVE www.youtube.com: " + (resolved is null ? "FAIL" : string.Join(", ", resolved.Take(4))));
        var restore = await dns.RestoreAutomaticAsync(settings, store);
        var restored = await dns.QueryStatusAsync(preset);
        Console.WriteLine($"RESTORE ok={restore.Ok} msg={restore.Message}");
        Console.WriteLine("RESTORED adapters=" + string.Join("; ", restored.Adapters.Select(a => $"{a.Name}:{a.ServersText}:static={a.IsStatic}")) + $" doh={restored.DohMode}");
        int code = apply.Ok && after.IsManagedOnPc && after.MatchesPreset && resolved is { Count: > 0 } && restore.Ok && !restored.Adapters.Any(a => a.IsStatic) ? 0 : 1;
        Console.WriteLine(code == 0 ? "DNS_TEST_OK" : "DNS_TEST_FAILED");
        return code;
    }
    case "autotune":
    {
        string depthArg = args.Length > 1 ? args[1] : "express";
        var depth = Enum.TryParse<AutotuneDepth>(depthArg, true, out var dd) ? dd : AutotuneDepth.Express;
        string scope = args.Length > 2 ? args[2] : "both";
        var engines = bypass.Engines.Where(e => e.IsAvailable).ToList();
        var ids = engines.Select(e => e.Id).ToList();
        if (scope == "modern") ids = engines.Where(e => e.Kind == EngineKind.Modern).Select(e => e.Id).ToList();
        else if (scope == "classic") ids = engines.Where(e => e.Kind == EngineKind.Classic).Select(e => e.Id).ToList();
        var request = new AutotuneRequest
        {
            EngineIds = ids, Targets = bypass.Settings.Targets.ToList(), Depth = depth,
            GenerateVariants = true, TimeoutMs = depth == AutotuneDepth.Express ? 2600 : 3000,
            BudgetSeconds = depth == AutotuneDepth.Express ? 240 : 600,
        };
        var service = new AutotuneService(log, bypass, probe, catalog);
        var progress = new Progress<AutotuneUpdate>(u =>
        {
            if (u.Kind == AutotuneUpdateKind.Log && !string.IsNullOrWhiteSpace(u.Message)) Console.WriteLine("   LOG " + u.Message);
            else if (u.Kind == AutotuneUpdateKind.Progress) Console.WriteLine($"   STEP {u.Percent:0}% {u.Stage}: {u.Detail}");
            else if (u.Kind == AutotuneUpdateKind.Candidate && u.Candidate is { } c) Console.WriteLine($"   CAND {c.DisplayName} [{c.EngineLabel}] {c.Status} score={c.Score:0} median={c.MedianScore:0} {c.Details}");
        });
        Console.WriteLine($"AUTOTUNE start depth={depth} scope={scope} engines={string.Join(',', ids)} targets={request.Targets.Count(t => t.IsEnabled)}");
        var report = await service.RunAsync(request, progress, CancellationToken.None);
        Console.WriteLine($"AUTOTUNE success={report.Success} cancelled={report.Cancelled} activated={report.Activated} winner={report.Winner?.FileName} engine={report.Winner?.EngineId} variants={report.VariantsBuilt}");
        Console.WriteLine("MESSAGE " + report.Message);
        foreach (var c in report.Results.OrderByDescending(c => c.MedianScore > 0 ? c.MedianScore : c.Score).ThenBy(c => c.LaunchFailed ? 1 : 0).ThenBy(c => c.LatencyMs).Take(12))
            Console.WriteLine($"  RESULT {c.DisplayName,-16} {c.EngineLabel,-24} median={c.MedianScore:0}/{c.MaxScore:0} score={c.Score:0} avg={c.LatencyMs:0}ms runs={c.Runs} {c.Status} {c.Details}");
        var st = bypass.GetStatus();
        Console.WriteLine($"AFTER running={st.Running} service={st.ServiceRunning} auto={st.ServiceAuto} managed={st.IsManagedByUs} tag={st.StrategyTag} state={st.ServiceState}");
        Console.WriteLine(report.Success && st.Running && st.ServiceAuto && st.IsManagedByUs ? "AUTOTUNE_TEST_OK" : "AUTOTUNE_TEST_FAILED");
        return report.Success && st.Running && st.ServiceAuto && st.IsManagedByUs ? 0 : 1;
    }
    case "lists-test":
    {
        string temp = Path.Combine(Path.GetTempPath(), "ZapretControlListsTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        int failed = 0;
        void Check(bool condition, string name) { Console.WriteLine((condition ? "PASS " : "FAIL ") + name); if (!condition) failed++; }
        try
        {
            var fakeEngine = new EngineInfo { Id = "test-engine", Name = "Test Engine", Version = "1.0", RootPath = temp, IsAvailable = true, ExecutableName = "winws.exe" };
            Directory.CreateDirectory(Path.Combine(temp, "lists"));
            File.WriteAllText(Path.Combine(temp, "lists", "list-general.txt"), "# built-in test\nbuiltin.example\nexisting.example\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(temp, "lists", "ipset-all.txt"), "203.0.113.113/32\n", new UTF8Encoding(false));
            var tempPaths = new AppPaths(temp);
            var tempLog = new LogService(Path.Combine(tempPaths.ControlDir, "logs"));
            var mgr = new ListManager(tempPaths, tempLog);
            mgr.EnsureUserFiles(new[] { fakeEngine });
            var listCatalog = mgr.GetCatalog(new[] { fakeEngine });
            Check(listCatalog.Count == 5, "catalog contains created user files and built-ins");
            var domains = listCatalog.First(f => f.FileName == "list-general-user.txt");
            Check(domains.Recommended && domains.IsUserList && domains.EntryCount == 0 && domains.Kind == "domain", "personal domain list metadata / hidden placeholder");
            var add = mgr.AddEntries(domains, "https://Example.COM/watch?v=1, sub.example.org; bad_host, 1.2.3.4");
            Check(add.Ok && add.Added == 2 && add.Errors.Count == 2, "mixed domain input: valid added, invalid reported");
            Check(add.Values.SequenceEqual(new[] { "example.com", "sub.example.org" }), "URL and uppercase normalized to domains");
            var text = File.ReadAllText(domains.FullPath, Encoding.UTF8);
            Check(text.Contains("example.com") && text.Contains("sub.example.org") && !text.Contains("domain.example.abc\n"), "domains written and placeholder removed");
            var dup = mgr.AddEntries(domains, "EXAMPLE.com");
            Check(dup.Ok && dup.Added == 0 && dup.Duplicates == 1, "duplicate detected case-insensitively");
            Check(mgr.AddEntries(domains, "bad_host") is { Ok: false } && mgr.AddEntries(domains, "1.2.3.4") is { Ok: false }, "invalid domain and IP rejected in domain list");
            var idn = mgr.AddEntries(domains, "https://президент.рф/путь");
            Check(idn.Ok && idn.Added == 1 && idn.Values[0].StartsWith("xn--"), "IDN domain converted to punycode: " + string.Join(',', idn.Values));
            var rm = mgr.RemoveEntries(domains, new[] { "example.com" });
            Check(rm.Ok && rm.Removed == 1 && mgr.ReadEntries(domains).Count == 2, "single entry removed");
            foreach (var val in mgr.ReadEntries(domains).ToList()) mgr.RemoveEntries(domains, new[] { val });
            Check(mgr.ReadEntries(domains).Count == 0 && File.ReadAllText(domains.FullPath).Contains("domain.example.abc"), "placeholder restored after removing last real domain");
            var builtin = listCatalog.First(f => f.FileName == "list-general.txt");
            Check(builtin.IsUserList == false && builtin.EntryCount == 2, "built-in list counted");
            var addBuiltin = mgr.AddEntries(builtin, "my-new-site.ru");
            Check(addBuiltin.Ok && addBuiltin.Added == 1 && mgr.ReadEntries(builtin).Contains("my-new-site.ru"), "built-in txt list accepts new site");
            File.WriteAllText(builtin.FullPath, File.ReadAllText(builtin.FullPath).Replace("existing.example\n", ""), new UTF8Encoding(false));
            var removeBuiltin = mgr.RemoveEntries(builtin, new[] { "my-new-site.ru", "existing.example" });
            Check(removeBuiltin.Ok && removeBuiltin.Removed == 1 && mgr.ReadEntries(builtin).SequenceEqual(new[] { "builtin.example" }), "missing value ignored while existing removed");
            var ipList = listCatalog.First(f => f.FileName == "ipset-exclude-user.txt");
            Check(ipList.Kind == "ip" && ipList.EntryCount == 0, "IP user list metadata / hidden sentinel");
            var addIp = mgr.AddEntries(ipList, "1.2.3.4/24, 2001:0db8::1/64, bad.com, 1.2.3.4/33");
            Check(addIp.Ok && addIp.Added == 2 && addIp.Errors.Count == 2 && addIp.Values.Contains("2001:db8::1/64"), "IP + CIDR accepted, IPv6 canonicalized, domain/bad mask rejected");
            var removeIp = mgr.RemoveEntries(ipList, addIp.Values.ToArray());
            Check(removeIp.Ok && mgr.ReadEntries(ipList).Count == 0 && File.ReadAllText(ipList.FullPath).Contains("203.0.113.113/32"), "IP placeholder restored after last real entry removed");
            var backups = Directory.Exists(mgr.BackupsRoot) ? Directory.GetFiles(mgr.BackupsRoot, "*.bak", SearchOption.AllDirectories).Length : 0;
            Check(backups >= 4, "automatic backups created: " + backups);
        }
        catch (Exception ex) { Console.WriteLine("FAIL exception: " + ex); failed++; }
        finally { try { Directory.Delete(temp, true); } catch { } }
        Console.WriteLine(failed == 0 ? "LISTS_TEST_OK" : $"LISTS_TEST_FAILED {failed}");
        return failed == 0 ? 0 : 1;
    }
    case "core-test":
    {
        string temp = Path.Combine(Path.GetTempPath(), "ZapretControlCoreTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        int failed = 0;
        void Check(bool condition, string name) { Console.WriteLine((condition ? "PASS " : "FAIL ") + name); if (!condition) failed++; }
        try
        {
            var tp = new AppPaths(temp); tp.EnsureDirectories();
            var tl = new LogService(tp.LogsDir);
            var prov = new EngineProvisioner(tp, tl);
            prov.EnsureInstalled();
            var engines = prov.GetEngines();
            var classic = engines.First(e => e.Kind == EngineKind.Classic);
            var modern = engines.First(e => e.Kind == EngineKind.Modern);
            Check(classic.IsAvailable && modern.IsAvailable, "both embedded engines extracted to isolated temp profile");
            string classicDll = Path.Combine(tp.ClassicDir, "bin", "WinDivert.dll"), modernDll = Path.Combine(tp.ModernDir, "bin", "WinDivert.dll");
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(classicDll))).ToLowerInvariant() == EngineProvisioner.OfficialWinDivertDllSha256
                && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(modernDll))).ToLowerInvariant() == EngineProvisioner.OfficialWinDivertDllSha256,
                "both staged engines extract the official WinDivert 2.2.2 DLL");
            string classicGeneralHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(tp.ClassicDir, "lists", "list-general.txt")))).ToLowerInvariant();
            string modernGeneralHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(tp.ModernDir, "lists", "list-general.txt")))).ToLowerInvariant();
            Check(classicGeneralHash == "9bcd915e90635562ad7332eab9b7e6ecce420ee344762423037ac6eff01d9dab"
                && modernGeneralHash == "1ffe3da68a9f4269f1201112775a7334dd756eda9bfbfdda8bb24de6b4fffd4e",
                "bundled general lists are the official Flowseal defaults for both engines");
            Check(!Directory.EnumerateFiles(Path.Combine(tp.ClassicDir, "lists"), "*.bak-*").Any()
                && !Directory.EnumerateFiles(Path.Combine(tp.ModernDir, "lists"), "*.bak-*").Any(),
                "public engine archives do not embed personal list backups");
            // Simulate an installed pre-3.10 modern engine whose DLL is temporarily locked by a running service.
            string modernMarker = Path.Combine(tp.ModernDir, ".zapret-control-version");
            File.WriteAllText(modernMarker, "modern-2.0.0|2.0.0|modern-2.0.0.zip");
            using (var lockedDll = new FileStream(modernDll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedDll.WriteByte(0); lockedDll.Flush();
                prov.EnsureInstalled();
                Check(File.ReadAllText(modernMarker).Trim() == "modern-2.0.0|2.0.0|modern-2.0.0.zip", "locked old WinDivert defers refresh without aborting engine provisioning");
            }
            prov.EnsureInstalled();
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(modernDll))).ToLowerInvariant() == EngineProvisioner.OfficialWinDivertDllSha256
                && File.ReadAllText(modernMarker).Trim() == "modern-2.0.0|" + EngineProvisioner.ModernProvisionVersion + "|modern-2.0.0.zip",
                "deferred WinDivert refresh replaces old DLL with official binary after the lock is released");

            // 1. Updating an engine must preserve every existing list file, including built-in names.
            string cg = Path.Combine(tp.ClassicDir, "lists", "list-general.txt");
            string customLarge = "# my own huge list\nmy-private-host.example\n" + string.Join("\n", Enumerable.Range(0, 500).Select(i => $"host{i}.custom.example")) + "\n";
            File.WriteAllText(cg, customLarge, new UTF8Encoding(false));
            string google = Path.Combine(tp.ClassicDir, "lists", "list-google.txt");
            string googleBefore = File.ReadAllText(google) + "\nmy-google-marker.example\n"; File.WriteAllText(google, googleBefore, new UTF8Encoding(false));
            string own = Path.Combine(tp.ClassicDir, "lists", "my-own-hosts.txt"); File.WriteAllText(own, "own.example\n", new UTF8Encoding(false));
            string ipAll = Path.Combine(tp.ClassicDir, "lists", "ipset-all.txt"); string ipBefore = "198.51.100.7/32\n198.51.100.8/32\n"; File.WriteAllText(ipAll, ipBefore, new UTF8Encoding(false));
            string modernExclude = Path.Combine(tp.ModernDir, "lists", "list-exclude.txt"); File.WriteAllText(modernExclude, "do-not-bypass.example\n", new UTF8Encoding(false));
            string modernWsFile = Path.Combine(tp.ModernDir, "utils", "youtube_ws.enabled"); File.WriteAllText(modernWsFile, "mode=ws-fake\r\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(tp.ClassicDir, ".zapret-control-version"), "classic-1.9.9d|old|old.zip");
            File.WriteAllText(Path.Combine(tp.ModernDir, ".zapret-control-version"), "modern-2.0.0|old|old.zip");
            prov.EnsureInstalled();
            Check(File.ReadAllText(cg) == customLarge, "customized list-general.txt survives engine update byte-for-byte");
            Check(File.ReadAllText(google) == googleBefore, "other modified built-in txt survives engine update");
            Check(File.Exists(own) && File.ReadAllText(own) == "own.example\n", "user-created txt in lists survives engine update");
            Check(File.ReadAllText(ipAll) == ipBefore, "custom ipset-all.txt survives engine update");
            Check(File.ReadAllText(modernExclude) == "do-not-bypass.example\n", "modern engine list-exclude.txt survives update");
            Check(File.ReadAllText(modernWsFile).Contains("ws-fake"), "engine toggle file survives update");
            Check(File.Exists(Path.Combine(tp.ClassicDir, "bin", "winws.exe")) && !File.ReadAllText(Path.Combine(tp.ClassicDir, ".zapret-control-version")).Contains("|old|"), "engine binaries and marker still refreshed");

            // 2. Engine option files and real argument expansion.
            var opts = new EngineOptionsService(tl);
            var cs = opts.Read(classic);
            Check(cs.GameFilterMode == "disabled" && cs.GameTcpRange == "1024-65535" && !cs.SupportsYoutubeWs, "classic defaults read");
            Check(!opts.Save(classic, "all", "0-80", "1024-65535", "disabled", "none").Ok, "invalid game port range rejected");
            Check(EngineOptionsService.NormalizePortRange("1024-1934, 1936-65535") == "1024-1934,1936-65535", "upstream-compatible port ranges normalized");
            var r1 = opts.Save(classic, "all", "1024-1934, 1936-65535", "1024-65535", "ws-fake", "none");
            Check(r1.Ok, "save game filter + ipset mode on classic: " + r1.Message);
            cs = opts.Read(classic);
            Check(cs.GameFilterMode == "all" && cs.GameTcpRange == "1024-1934,1936-65535" && cs.IpSetMode == "none" && cs.YoutubeWsMode == "disabled", "classic options read back; youtube ws ignored on classic");
            string rawLegacy = "%BIN%winws.exe --wf-tcp=80,443,%GameFilterTCP% --wf-udp=443,%GameFilterUDP% --filter-tcp=%GameFilterTCP% --filter-udp=%GameFilterUDP%";
            string expanded = CommandBuilder.Expand(rawLegacy, classic);
            Check(expanded.Contains("--wf-tcp=80,443,1024-1934,1936-65535") && expanded.Contains("--filter-udp=1024-65535"), "CommandBuilder uses enabled Game Filter ranges");
            Check(opts.Save(classic, "tcp", "1024-65535", "2000-3000", "disabled", "none").Ok, "switch to TCP-only Game Filter");
            expanded = CommandBuilder.Expand(rawLegacy, classic);
            Check(expanded.Contains("--filter-tcp=1024-65535") && expanded.Contains("--filter-udp=12") && expanded.Contains("--wf-udp=443,12"), "TCP-only filter keeps UDP excluded");
            Check(opts.Save(classic, "disabled", "1024-65535", "1024-65535", "disabled", "none").Ok, "disable Game Filter");
            expanded = CommandBuilder.Expand(rawLegacy, classic);
            Check(expanded.Contains("--filter-tcp=12") && expanded.Contains("--wf-udp=443,12"), "disabled Game Filter expands to upstream port 12");

            var ms = opts.Read(modern);
            Check(ms.SupportsYoutubeWs && ms.YoutubeWsMode == "ws-fake", "modern reads preserved youtube_ws mode");
            string mIp = Path.Combine(tp.ModernDir, "lists", "ipset-all.txt");
            string mIpHint = "203.0.113.105/32\n203.0.113.106/32\n";
            File.WriteAllText(mIp, mIpHint, new UTF8Encoding(false));
            string mBackup = mIp + ".backup"; if (File.Exists(mBackup)) File.Delete(mBackup);
            var rs = opts.Save(modern, "disabled", "1024-65535", "1024-65535", "ws-disorder2", "none");
            Check(rs.Ok && opts.Read(modern).IpSetMode == "none" && File.ReadAllText(mIp).Contains("203.0.113.113/32"), "IPSet loaded -> none saves backup and writes sentinel");
            Check(File.Exists(mBackup) && File.ReadAllText(mBackup) == mIpHint, "IPSet backup preserves real addresses");
            string rawWs = "%BIN%winws2.exe %YoutubeWSOptions% --x %YoutubeWSProfile%";
            expanded = CommandBuilder.Expand(rawWs, modern);
            Check(expanded.Contains("--lua-init=@") && expanded.Contains("wssize-compensate.lua") && expanded.Contains("multidisorder:pos=1,sld+2,midsld+2,endhost-3"), "modern ws-disorder2 profile expanded");
            Check(opts.Save(modern, "disabled", "1024-65535", "1024-65535", "ws-fake", "any").Ok && opts.Read(modern).IpSetMode == "any" && new FileInfo(mIp).Length == 0, "IPSet none -> any empties active list only");
            expanded = CommandBuilder.Expand(rawWs, modern);
            Check(expanded.Contains("--blob=gz:0x00000000") && expanded.Contains("--lua-desync=fake:blob=gz"), "modern ws-fake profile includes blob option");
            Check(opts.Save(modern, "disabled", "1024-65535", "1024-65535", "disabled", "loaded").Ok && opts.Read(modern).IpSetMode == "loaded" && File.ReadAllText(mIp) == mIpHint, "IPSet any -> loaded restores saved addresses");
            expanded = CommandBuilder.Expand(rawWs, modern);
            Check(!expanded.Contains("wssize_first_retry"), "disabled YouTube WS removes profile from command line");
            File.Delete(mBackup); File.WriteAllText(mIp, "203.0.113.113/32\r\n", new UTF8Encoding(false));
            Check(!opts.Save(modern, "disabled", "1024-65535", "1024-65535", "disabled", "loaded").Ok, "cannot select loaded ipset without backup");

            // 3. DPAPI token storage.
            var secrets = new SecretStore(tp.ControlDir, tl);
            string token = "unit-test-token-not-a-pat";
            secrets.SaveToken(token);
            Check(secrets.HasStoredToken && secrets.HasToken && secrets.LoadToken() == token, "optional personal token round-trips through DPAPI store");
            byte[] stored = File.ReadAllBytes(secrets.TokenPath);
            Check(!Encoding.UTF8.GetString(stored).Contains(token) && !stored.SequenceEqual(Encoding.UTF8.GetBytes(token)), "token is not stored as plain text");
            secrets.ClearToken(); Check(!secrets.HasStoredToken && !secrets.HasToken && secrets.LoadToken() == "" && secrets.LoadToken() != token, "personal token can be removed; no credential remains");

            // 4. Signed public-release manifests, pinned key and integrally verified download.
            using var signer = RSA.Create(3072);
            string publicPem = signer.ExportSubjectPublicKeyInfoPem();
            byte[] installerBytes = RandomNumberGenerator.GetBytes(350_000);
            string installerSha = UpdateSecurity.Sha256Hex(installerBytes);
            string notes = "• Обновление доверенного круга\n• Проверка подписи и SHA-256";
            var manifest = new UpdateManifest { Schema = 1, Version = "9.9.0", PublishedAt = "2026-12-20T00:00:00Z", Notes = notes, Installer = new UpdateInstallerAsset { AssetName = "ZapretControl_Setup_9.9.0.exe", Sha256 = installerSha, Size = installerBytes.Length } };
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(manifest);
            byte[] sig = signer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            string envelope = JsonSerializer.Serialize(new SignedUpdateEnvelope { Schema = 1, Payload = Convert.ToBase64String(payload), Signature = Convert.ToBase64String(sig) });
            var verified = UpdateSecurity.VerifyEnvelope(envelope, publicPem);
            Check(verified.Version == "9.9.0" && verified.Notes == notes && verified.Installer.Sha256 == installerSha, "RSA-PSS signed manifest verified with test public key");
            bool tamperRejected = false;
            try { UpdateSecurity.VerifyEnvelope(envelope, RSA.Create(2048).ExportSubjectPublicKeyInfoPem()); } catch (CryptographicException) { tamperRejected = true; }
            Check(tamperRejected, "manifest signed by another key is rejected");
            bool prodRejectsTestKey = false;
            try { UpdateSecurity.VerifyEnvelope(envelope); } catch (CryptographicException) { prodRejectsTestKey = true; }
            Check(prodRejectsTestKey, "production public key embedded in app rejects foreign signatures");
            byte[] changedPayload = payload.ToArray(); changedPayload[^2] ^= 0x01;
            string tampered = JsonSerializer.Serialize(new SignedUpdateEnvelope { Schema = 1, Payload = Convert.ToBase64String(changedPayload), Signature = Convert.ToBase64String(sig) });
            bool tamperedRejected = false; try { UpdateSecurity.VerifyEnvelope(tampered, publicPem); } catch (CryptographicException) { tamperedRejected = true; }
            Check(tamperedRejected, "tampered signed payload is rejected");
            Check(SemVer.TryCompare("9.9.0", "3.4.0", out int vcmp) && vcmp > 0 && SemVer.TryCompare("9.9.0","9.9.0-beta.2", out int vp) && vp > 0, "semantic version comparison handles releases and prereleases");

            var handler = new FakeGitHubHandler(envelope, installerBytes);
            var svc = new SelfUpdateService(tp, tl, handler, publicPem, "https://api.github.test");
            var info = await svc.CheckAsync("trusted/private-repo", "good-token", false, "3.4.0");
            Check(info.Ok && info.HasUpdate && info.LatestVersion == "9.9.0" && info.Notes == notes && info.Sha256 == installerSha && info.AssetApiUrl.EndsWith("/asset/installer"), "GitHub release checked, signed manifest selected: " + info.Message);
            Check(handler.AllRequestsHadGoodAuth, "optional bearer token sent to private GitHub API and asset endpoints");
            var rollbackInfo = await svc.CheckAsync("trusted/private-repo", "good-token", false, "9.10.0", default, rollback: true);
            Check(rollbackInfo.Ok && rollbackInfo.IsRollback && !rollbackInfo.HasUpdate && rollbackInfo.LatestVersion == "9.9.0" && rollbackInfo.Sha256 == installerSha, "rollback selects an older signed stable release and keeps update flag separate");
            var noRollback = await svc.CheckAsync("trusted/private-repo", "good-token", false, "9.9.0", default, rollback: true);
            var noRollbackOlder = await svc.CheckAsync("trusted/private-repo", "good-token", false, "3.18.0", default, rollback: true);
            Check(!noRollback.Ok && !noRollbackOlder.Ok && noRollback.Message.Contains("Не найден"), "rollback fails closed when no older compatible release exists or current version predates schema 3.19");
            var cancelledDownloadInfo = new AppUpdateInfo { Ok = true, HasUpdate = true, LatestVersion = "9.8.0-cancel", AssetApiUrl = info.AssetApiUrl, AssetName = info.AssetName, InstallerSize = info.InstallerSize, Sha256 = info.Sha256 };
            using var cancelledDownload = new CancellationTokenSource(); cancelledDownload.Cancel();
            bool downloadCancelled = false; try { await svc.DownloadInstallerAsync(cancelledDownloadInfo, "good-token", null, cancelledDownload.Token); } catch (OperationCanceledException) { downloadCancelled = true; }
            Check(downloadCancelled && !File.Exists(Path.Combine(svc.UpdatesDir, "9.8.0-cancel", info.AssetName)) && !File.Exists(Path.Combine(svc.UpdatesDir, "9.8.0-cancel", info.AssetName + ".download")), "installer download honors a cancelled token and leaves no partial file");
            var badToken = await svc.CheckAsync("trusted/private-repo", "wrong-token", false, "3.4.0");
            Check(!badToken.Ok && badToken.Message.Contains("401"), "wrong GitHub token reported clearly");
            Check(!(await svc.CheckAsync("bad repo!", "good-token", false, "3.4.0")).Ok, "invalid repo slug rejected before network");
            Check(!(await svc.CheckAsync("trusted/private-repo", "", false, "3.4.0")).Ok, "private repository still requires the user's optional token");
            var current = await svc.CheckAsync("trusted/private-repo", "good-token", false, "9.9.0");
            Check(current.Ok && !current.HasUpdate, "same version reported as up to date");
            var download = await svc.DownloadInstallerAsync(info, "good-token");
            Check(File.Exists(download) && File.ReadAllBytes(download).SequenceEqual(installerBytes), "installer downloaded into versioned updates folder");
            handler.CorruptInstaller = true;
            Directory.Delete(svc.UpdatesDir, true);
            bool corruptedRejected = false; try { await svc.DownloadInstallerAsync(info, "good-token"); } catch (InvalidDataException) { corruptedRejected = true; }
            Check(corruptedRejected && !File.Exists(Path.Combine(svc.UpdatesDir, "9.9.0", info.AssetName)) && !File.Exists(Path.Combine(svc.UpdatesDir, "9.9.0", info.AssetName + ".download")), "hash mismatch deletes corrupt installer and leaves no staged file");

            // 4b. Default public channel is anonymous: no token stored, no Authorization header on API or asset requests.
            var anonHandler = new FakeGitHubHandler(envelope, installerBytes) { AcceptAnonymous = true };
            var anonSvc = new SelfUpdateService(tp, tl, anonHandler, publicPem, "https://api.github.test");
            var anonInfo = await anonSvc.CheckAsync(AppSettings.DefaultUpdateRepo, "", false, "3.4.0");
            Check(anonInfo.Ok && anonInfo.HasUpdate && anonInfo.LatestVersion == "9.9.0" && anonInfo.Sha256 == installerSha, "public GitHub release checked and signed manifest verified without a token: " + anonInfo.Message);
            Check(anonHandler.Requests.Count == 2 && anonHandler.NoAuthorizationSent, "anonymous check sends no Authorization header to release list or manifest");
            string anonDownload = await anonSvc.DownloadInstallerAsync(anonInfo, "");
            Check(File.Exists(anonDownload) && File.ReadAllBytes(anonDownload).SequenceEqual(installerBytes) && anonHandler.Requests.Count == 3 && anonHandler.NoAuthorizationSent, "anonymous installer download succeeds and still sends no Authorization header");

            // 5. Support report archive built in the temporary app paths; system queries are read-only.
            var sp = new SupportReportService(tp, tl, bypass, new DnsService(tl), new DiagnosticsService(probe), opts, "3.4.0-test");
            Check(sp.ReportsDir.EndsWith(Path.Combine("control", "reports"), StringComparison.OrdinalIgnoreCase), "support report directory is under control data");
            string reportPath = await sp.CreateAsync();
            bool reportValid = false;
            if (File.Exists(reportPath))
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(reportPath);
                var names = zip.Entries.Select(e => e.FullName).ToList();
                using var sr = new StreamReader(zip.GetEntry("report.txt")!.Open(), Encoding.UTF8);
                string body = await sr.ReadToEndAsync();
                reportValid = names.Contains("report.txt") && names.Contains("latest-log.txt") && body.Contains("3.4.0-test") && body.Contains("=== DNS НА ПК ===") && body.Contains("=== ВОЗМОЖНЫЕ КОНФЛИКТЫ ===") && !body.Contains("github-token.dat");
            }
            Check(reportValid, "diagnostic zip contains report/log and no secret token files");
        }
        catch (Exception ex) { Console.WriteLine("FAIL exception: " + ex); failed++; }
        finally { try { Directory.Delete(temp, true); } catch { } }
        Console.WriteLine(failed == 0 ? "CORE_TEST_OK" : $"CORE_TEST_FAILED {failed}");
        return failed == 0 ? 0 : 1;
    }
    case "tgws-test":
    {
        string temp = Path.Combine(Path.GetTempPath(), "ZapretControlTgWsTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        int failed = 0;
        void Check(bool condition, string name) { Console.WriteLine((condition ? "PASS " : "FAIL ") + name); if (!condition) failed++; }
        TgWsProxyService? tg = null;
        string? previousAutostartValue = null; bool autostartTestPassed = false;
        try
        {
            try { using var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); previousAutostartValue = runKey?.GetValue(TgWsProxyService.AutostartValueName) as string; } catch { }
            // Automatic ink selection: bright turquoise/lime/amber need dark text; dark accents need light text.
            var cyan = new RgbColor(85, 230, 245); var lime = new RgbColor(201, 247, 107); var amber = new RgbColor(255, 180, 84); var coral = new RgbColor(255, 122, 107);
            var darkBlue = new RgbColor(40, 75, 115);
            Check(ColorContrast.ChooseInk(cyan) == ColorContrast.DarkInk && ColorContrast.ChooseInk(lime) == ColorContrast.DarkInk && ColorContrast.ChooseInk(amber) == ColorContrast.DarkInk && ColorContrast.ChooseInk(coral) == ColorContrast.DarkInk, "bright accent colors automatically receive dark ink");
            Check(ColorContrast.ChooseInk(darkBlue) == ColorContrast.LightInk, "dark accent color automatically receives light ink");
            Check(ColorContrast.ContrastRatio(cyan, ColorContrast.DarkInk) >= 7.0, "dark ink on cyan has high WCAG contrast: " + ColorContrast.ContrastRatio(cyan, ColorContrast.DarkInk).ToString("0.00"));
            Check(ColorContrast.ContrastRatio(coral, ColorContrast.DarkInk) >= 4.5, "new coral accent has readable dark ink: " + ColorContrast.ContrastRatio(coral, ColorContrast.DarkInk).ToString("0.00"));
            Check(ColorContrast.ContrastRatio(darkBlue, ColorContrast.LightInk) >= 4.5, "light ink on dark accent is readable: " + ColorContrast.ContrastRatio(darkBlue, ColorContrast.LightInk).ToString("0.00"));
            Check(TgWsProxyService.IsTailscaleAddress(IPAddress.Parse("100.111.11.27")) && TgWsProxyService.IsTailscaleAddress(IPAddress.Parse("100.127.255.254")),
                "Tailscale addresses inside 100.64.0.0/10 are recognized");
            Check(!TgWsProxyService.IsTailscaleAddress(IPAddress.Parse("100.63.255.255")) && !TgWsProxyService.IsTailscaleAddress(IPAddress.Parse("100.128.0.1")) && !TgWsProxyService.IsTailscaleAddress(IPAddress.Parse("127.0.0.1")) && !TgWsProxyService.IsTailscaleAddress(IPAddress.Parse("192.168.1.10")),
                "loopback, LAN and addresses outside Tailscale CGNAT range are rejected");

            var tp = new AppPaths(temp); tp.EnsureDirectories(); var tl = new LogService(tp.LogsDir);
            tg = new TgWsProxyService(tp, tl);
            tg.EnsureInstalled();
            var st = tg.GetState();
            Check(File.Exists(tg.ExePath) && new FileInfo(tg.ExePath).Length == TgWsProxyService.ExpectedSize, "embedded official tg-ws-proxy extracted (" + TgWsProxyService.ExpectedSize + " bytes)");
            Check(string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tg.ExePath))).ToLowerInvariant(), TgWsProxyService.ExpectedSha256), "embedded binary matches pinned v1.12.0 SHA-256");
            Check(File.Exists(tg.LicensePath) && File.ReadAllText(tg.LicensePath).Contains("MIT License") && File.ReadAllText(tg.LicensePath).Contains("Flowseal"), "MIT license and Flowseal copyright extracted next to binary");
            Check(File.Exists(tg.ConfigPath) && st.ConfigOk && st.Port == 1443 && st.Host == "127.0.0.1" && st.Link.StartsWith("tg://proxy?server=127.0.0.1&port=1443&secret=dd") && st.Link.Length > 70, "portable config created with random secret and tg:// link format");
            Check(File.Exists(Path.Combine(tg.DataDir, ".first_run_done_mtproto")) && File.Exists(Path.Combine(tg.DataDir, ".ipv6_warned")), "first-run upstream dialogs suppressed via portable markers");
            Check(!st.TailscaleAccessEnabled && st.Host == "127.0.0.1" && st.Link.StartsWith("tg://proxy?server=127.0.0.1&"), "new profile defaults to loopback-only Telegram access");
            Check(!tg.SavePort(0).Ok && !tg.SavePort(70000).Ok, "invalid proxy ports rejected");
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start(); int freePort = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            var sp = tg.SavePort(freePort); Check(sp.Ok && tg.GetState().Port == freePort, "custom free port saved: " + freePort);
            if (st.ExternalInstanceRunning)
            {
                // The upstream binary has a per-user single-instance mutex. Never kill the user's real running proxy for a test.
                Console.WriteLine("SKIP runtime launch checks: another tg-ws-proxy instance is already running on this Windows account.");
                Check(tg.GetState().Link.Contains($"port={freePort}") && tg.GetState().Link.Contains("secret=dd" + tg.GetState().Secret), "connection link reflects saved port and secret");
            }
            else
            {
                Check(!st.Running && !st.Listening, "proxy not running before start");
                var start = await tg.StartAsync();
                st = tg.GetState();
                Check(start.Ok && st.Running && st.Listening && st.ProcessIds.Length > 0, "embedded tg-ws-proxy launched, listens on local port: " + start.Message + " / " + string.Join(",", st.ProcessIds));
                Check(st.Link.Contains($"port={freePort}") && st.Link.Contains("secret=dd" + st.Secret), "connection link reflects saved port and secret");
                var stop = await tg.StopAsync(); st = tg.GetState();
                Check(stop.Ok && !st.Running && !st.Listening, "embedded tg-ws-proxy stopped cleanly: " + stop.Message);
                var start2 = await tg.StartAsync(); var st2 = tg.GetState();
                Check(start2.Ok && st2.Running && st2.Listening, "second start works after stop");
                var stop2 = await tg.StopAsync();
                Check(stop2.Ok, "cleanup stop after second start");
            }
            var autoon = tg.SetAutostart(true); var regOn = TgWsProxyService.IsAutostartRegistered();
            var autooff = tg.SetAutostart(false);
            Check(autoon.Ok && regOn && autooff.Ok && !TgWsProxyService.IsAutostartRegistered(), "proxy autostart Run value can be enabled and removed");
            if (autoon.Ok && regOn && autooff.Ok && !TgWsProxyService.IsAutostartRegistered()) autostartTestPassed = true;
        }
        catch (Exception ex) { Console.WriteLine("FAIL exception: " + ex); failed++; }
        finally
        {
            try { if (tg is not null) { if (!autostartTestPassed) tg.SetAutostart(false); await tg.StopAsync(); } } catch { }
            // The upstream autostart value is shared per Windows user. The test never leaves the real setting changed.
            try
            {
                const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
                using var key = Registry.CurrentUser.CreateSubKey(runKey);
                if (previousAutostartValue is not null) key.SetValue(TgWsProxyService.AutostartValueName, previousAutostartValue, RegistryValueKind.String);
                else key.DeleteValue(TgWsProxyService.AutostartValueName, false);
            }
            catch { }
            try { Directory.Delete(temp, true); } catch { }
        }
        Console.WriteLine(failed == 0 ? "TGWS_TEST_OK" : $"TGWS_TEST_FAILED {failed}");
        return failed == 0 ? 0 : 1;
    }
    case "assist-test":
    {
        string temp = Path.Combine(Path.GetTempPath(), "ZapretControlAssistTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        int failed = 0;
        void Check(bool condition, string name) { Console.WriteLine((condition ? "PASS " : "FAIL ") + name); if (!condition) failed++; }
        try
        {
            // 1. Markdown release notes -> safe native blocks.
            string md = "# Zapret Control 3.8.0 — тест\n\n## Что нового\n- **Жирный** пункт и `код`\n- [Ссылка](https://example.com/docs)\n\nОбычный абзац с *курсивом*.\n\n1. Первый шаг\n2. Второй шаг\n\n> Важное примечание\n\n<script>alert('x')</script>";
            var blocks = ReleaseNotesMarkdown.Parse(md);
            Check(blocks.Count >= 8 && blocks[0].Kind == MarkdownBlockKind.Heading1 && blocks[0].PlainText == "Zapret Control 3.8.0 — тест", "Markdown H1 parsed without raw #");
            Check(blocks.Any(b => b.Kind == MarkdownBlockKind.Heading2 && b.PlainText == "Что нового"), "Markdown H2 parsed as heading");
            var bullet = blocks.First(b => b.Kind == MarkdownBlockKind.Bullet && b.Inlines.Any(i => i.Bold));
            Check(bullet.Inlines.Any(i => i.Text == "Жирный" && i.Bold) && bullet.Inlines.Any(i => i.Text == "код" && i.Code), "Markdown bold and inline code parsed");
            var link = blocks.SelectMany(b => b.Inlines).FirstOrDefault(i => i.LinkUrl.Length > 0);
            Check(link is not null && link.Text == "Ссылка" && link.LinkUrl == "https://example.com/docs", "Markdown link target extracted");
            Check(blocks.Count(b => b.Kind == MarkdownBlockKind.Numbered) == 2 && blocks.Any(b => b.Kind == MarkdownBlockKind.Quote), "ordered list and quote parsed");
            Check(blocks.Any(b => b.PlainText.Contains("<script>alert('x')</script>")), "raw HTML stays literal text, not markup");
            Check(ReleaseNotesMarkdown.Parse("").Count == 0, "empty release notes produce empty document");

            // 2. Offline QR pixels.
            string sampleLink = "tg://proxy?server=100.64.1.27&port=1443&secret=dd" + new string('a', 32);
            var qr = TelegramQrCode.Create(sampleLink, 6);
            Check(qr.Width == qr.Height && qr.Width == qr.Modules * qr.Scale && qr.Modules >= 45 && qr.Bgra.Length == qr.Width * qr.Height * 4, "QR bitmap has square integer-scaled module matrix: " + qr.Modules + " modules");
            Check(qr.Bgra.Where((_, i) => i % 4 is 0 or 1 or 2).All(v => v is 0 or 255) && qr.Bgra.Where((_, i) => i % 4 == 3).All(v => v == 255) && qr.Bgra.Any(v => v == 0), "QR uses opaque black and white pixels");
            Check(!qr.Bgra.SequenceEqual(TelegramQrCode.Create(sampleLink.Replace("1443", "1444"), 6).Bgra), "different Telegram endpoints produce different QR matrices");
            if (args.Length > 1)
            {
                using var fs = File.Create(args[1]); using var bw = new BinaryWriter(fs);
                int size = qr.Width * qr.Height * 4; bw.Write((ushort)0x4D42); bw.Write(54 + size); bw.Write(0); bw.Write(54); bw.Write(40); bw.Write(qr.Width); bw.Write(qr.Height); bw.Write((ushort)1); bw.Write((ushort)32); bw.Write(0); bw.Write(size); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
                for (int y = qr.Height - 1; y >= 0; y--) bw.Write(qr.Bgra, y * qr.Width * 4, qr.Width * 4);
            }

            // 3. Public update channel: fresh profile has no credential and defaults to the public repository.
            var paths2 = new AppPaths(temp); paths2.EnsureDirectories();
            var log2 = new LogService(paths2.LogsDir); var secrets2 = new SecretStore(paths2.ControlDir, log2);
            Check(secrets2.LoadToken() == "" && !secrets2.HasToken && !secrets2.HasStoredToken, "fresh profile has no embedded GitHub token");
            var defaults = new AppSettings();
            Check(defaults.UpdateRepo == "TaenoInoe/zapret-control-panel" && defaults.WatchdogEnabled == false, "public update channel is default and watchdog is opt-in");
            var legacyChannel = new AppSettings { UpdateRepo = "TaenoInoe/zapret-control-updates" }; SettingsStore.Normalize(legacyChannel);
            Check(legacyChannel.UpdateRepo == "TaenoInoe/zapret-control-panel", "settings from the former private channel migrate to the public repository");
            var renamedChannel = new AppSettings { UpdateRepo = "TaenoInoe/zapret-control" }; SettingsStore.Normalize(renamedChannel);
            Check(renamedChannel.UpdateRepo == "TaenoInoe/zapret-control-panel", "settings from the former public slug migrate to the renamed repository");

            // 4. Backup/restore user data, secret exclusion, symmetric tamper rejection.
            var store2 = new SettingsStore(paths2, log2);
            var s = new AppSettings { AccentColor = "#FF7A6B", ActiveEngineId = "modern-2.0.0", ActiveStrategy = "general (ALT).bat", WatchdogEnabled = true, WatchdogIntervalMinutes = 0, WatchdogMinScorePercent = 120 };
            store2.Save(s);
            Check(s.WatchdogIntervalMinutes == 1 && s.WatchdogMinScorePercent == 100 && s.SchemaVersion == 11 && s.UiLanguage == "ru" && s.QuickModes.Count == 0, "new settings normalize watchdog interval and threshold, default language and unassigned quick modes");
            secrets2.SaveToken("personal-test-secret-not-for-backup");
            string eng = Path.Combine(paths2.EnginesDir, "classic-1.9.9d");
            string lists = Path.Combine(eng, "lists"); string utils = Path.Combine(eng, "utils"); Directory.CreateDirectory(lists); Directory.CreateDirectory(utils);
            string userList = Path.Combine(lists, "list-general-user.txt"); File.WriteAllText(userList, "example.org\nbackup-original\n");
            string customBat = Path.Combine(eng, "general (MY-BEST).bat"); File.WriteAllText(customBat, "@echo my-best\n");
            string enabled = Path.Combine(utils, "game_filter.enabled"); File.WriteAllText(enabled, "1024-65535\n");
            Directory.CreateDirectory(Path.Combine(eng, "bin")); File.WriteAllText(Path.Combine(eng, "bin", "winws.exe"), "binary-not-for-backup");
            string tgwsDir = Path.Combine(paths2.RoamingRoot, "tgws", "TgWsProxy_data"); Directory.CreateDirectory(tgwsDir); File.WriteAllText(Path.Combine(tgwsDir, "config.json"), "{\"secret\":\"telegram-secret-not-for-backup\"}");
            var backup = new BackupService(paths2, log2);
            string archive = Path.Combine(temp, "profile-backup.zip");
            var exported = backup.Export(archive);
            Check(exported.Ok && File.Exists(archive), "backup export creates ZIP: " + exported.Message);
            string allText = ""; List<string> names = new();
            using (var z = System.IO.Compression.ZipFile.OpenRead(archive))
            {
                names = z.Entries.Select(e => e.FullName).ToList();
                foreach (var e in z.Entries) { using var sr = new StreamReader(e.Open(), Encoding.UTF8); allText += sr.ReadToEnd() + "\n"; }
            }
            Check(names.Contains(BackupService.ManifestName) && names.Contains("settings.json") && names.Contains("engines/classic-1.9.9d/lists/list-general-user.txt") && names.Contains("engines/classic-1.9.9d/general (MY-BEST).bat") && names.Contains("engines/classic-1.9.9d/utils/game_filter.enabled"), "backup contains settings, txt lists, personal strategies and utility flags");
            Check(!names.Any(n => n.Contains("/bin/")) && !allText.Contains("personal-test-secret-not-for-backup") && !allText.Contains("telegram-secret-not-for-backup") && !allText.Contains("binary-not-for-backup"), "backup excludes tokens, Telegram secret, binaries and logs");
            Check(!BackupService.IsAllowedRelative("../outside.txt") && !BackupService.IsAllowedRelative("engines/../evil.bat") && !BackupService.IsAllowedRelative("/absolute") && !BackupService.IsAllowedRelative("engines/classic/bin/winws.exe") && BackupService.IsAllowedRelative("engines/classic-1.9.9d/lists/list-general-user.txt"), "backup whitelist rejects path traversal and binaries");
            File.WriteAllText(userList, "changed-after-backup\n"); File.WriteAllText(customBat, "@echo changed\n"); s.AccentColor = "#55E6F5"; store2.Save(s);
            var restored = backup.Restore(archive);
            Check(restored.Ok && restored.AppliedFiles == 3 && restored.RestoredSettings is not null && restored.RestoredSettings.AccentColor == "#FF7A6B" && restored.RestoredSettings.WatchdogEnabled, "restore validates archive and returns original settings: " + restored.Message);
            Check(File.ReadAllText(userList) == "example.org\nbackup-original\n" && File.ReadAllText(customBat) == "@echo my-best\n" && File.ReadAllText(enabled) == "1024-65535\n", "restore brings back lists, personal strategy and option flags");
            Check(File.Exists(restored.PreRestoreBackupPath) && restored.PreRestoreBackupPath.StartsWith(backup.BackupsDir, StringComparison.OrdinalIgnoreCase), "pre-restore snapshot of current state is kept automatically");
            BackupService.ApplySettings(s, restored.RestoredSettings!); store2.Save(s);
            Check(store2.Load().AccentColor == "#FF7A6B" && store2.Load().ActiveStrategy == "general (ALT).bat" && secrets2.LoadToken() == "personal-test-secret-not-for-backup", "applying restored settings preserves the user's current GitHub token");
            string tamperedArchive = Path.Combine(temp, "tampered.zip"); File.Copy(archive, tamperedArchive);
            using (var z = System.IO.Compression.ZipFile.Open(tamperedArchive, System.IO.Compression.ZipArchiveMode.Update))
            {
                string name = "engines/classic-1.9.9d/lists/list-general-user.txt"; z.GetEntry(name)!.Delete();
                using var sw = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false)); sw.Write("example.org\nXackup-original\n");
            }
            var bad = backup.Restore(tamperedArchive);
            Check(!bad.Ok && bad.Message.Contains("контрольная сумма", StringComparison.OrdinalIgnoreCase) && File.ReadAllText(userList) == "example.org\nbackup-original\n", "tampered backup is rejected before changing profile files");

            // 5. Optional watchdog state machine: suspect -> recover / alert, no notification spam.
            var policy = new AvailabilityWatchdogPolicy(2);
            Check(policy.Evaluate(true, true, "A", "") == WatchdogDecision.Healthy && policy.ConsecutiveFailures == 0, "watchdog healthy check resets failures");
            Check(policy.Evaluate(true, false, "B", "A") == WatchdogDecision.Suspicious && policy.ConsecutiveFailures == 1, "first bad check is only suspicion");
            Check(policy.Evaluate(true, false, "B", "A") == WatchdogDecision.Recover, "second bad check requests rollback to a different last-known-good strategy");
            Check(policy.Evaluate(true, false, "B", "A") == WatchdogDecision.Idle, "watchdog does not repeat recovery signal on every tick");
            policy.Reset();
            Check(policy.Evaluate(true, false, "A", "A") == WatchdogDecision.Suspicious && policy.Evaluate(true, false, "A", "A") == WatchdogDecision.Alert, "if current is already last-good, watchdog alerts for manual action instead of restart loop");
            policy.Reset();
            Check(policy.Evaluate(true, false, "B", "") == WatchdogDecision.Suspicious && policy.Evaluate(true, false, "B", "") == WatchdogDecision.Alert, "without any previous healthy strategy only manual alert is possible");
            Check(policy.Evaluate(false, false, "B", "A") == WatchdogDecision.Idle && policy.ConsecutiveFailures == 0, "stopped bypass is not treated as failure");
            Check(policy.Evaluate(true, true, "B", "A") == WatchdogDecision.Healthy, "healthy new strategy becomes next remembered candidate");

            // 6. Elevated autostart uses a per-user highest-privileges logon task, not an unreliable HKCU Run value.
            string taskScript = StartupRegistration.BuildRegisterScript(@"C:\Program Files\Zapret Control\O'Brien\ZapretControl.exe");
            Check(taskScript.Contains("New-ScheduledTaskTrigger -AtLogOn") && taskScript.Contains("-LogonType Interactive -RunLevel Highest"), "autostart task runs at user logon with highest privileges");
            Check(taskScript.Contains("-Execute $exe -Argument '--minimized'") && taskScript.Contains(@"C:\Program Files\Zapret Control\O''Brien\ZapretControl.exe"), "autostart task command quotes exe path and passes --minimized");
            Check(taskScript.Contains("-ExecutionTimeLimit ([TimeSpan]::Zero)") && taskScript.Contains("-MultipleInstances IgnoreNew") && taskScript.Contains("-RestartCount 3"), "autostart task has no time limit, avoids duplicates and restarts on failure");
            Check(StartupRegistration.TaskName == "Zapret Control" && StartupRegistration.BuildUnregisterScript().Contains("Unregister-ScheduledTask -TaskName $task -Confirm:$false") && StartupRegistration.BuildUnregisterScript().Contains("ZC_TASK_REMOVED"), "autostart task can be removed cleanly on disable/uninstall");

            Check(StartupRegistration.ShouldStartHidden(true, new[] { "--minimized" }) && !StartupRegistration.ShouldStartHidden(false, new[] { "--minimized" }) && !StartupRegistration.ShouldStartHidden(true, new[] { "--page", "overview" }), "only scheduled tray launch with StartMinimized uses transparent startup-only window");
            Check(!StartupRegistration.NeedsRegistration(hasTask: true, desiredEnabled: true, hasLegacyRun: false) && StartupRegistration.NeedsRegistration(true, false, false) && StartupRegistration.NeedsRegistration(false, true, false) && StartupRegistration.NeedsRegistration(true, true, true), "existing autostart task is not rewritten each launch; mismatches and legacy migration still register");

            // 6a. DNS diagnostics codec/parser and benchmark report with injected HTTP/UDP transports (no real network in tests).
            byte[] wireQuery = DnsWireFormat.BuildQuery("example.com", 0x1234);
            Check(wireQuery.Length == 29 && wireQuery[0] == 0x12 && wireQuery[1] == 0x34 && wireQuery[2] == 0x01 && wireQuery[4] == 0 && wireQuery[5] == 1 && wireQuery[12] == 7 && wireQuery[29 - 4] == 0 && wireQuery[^1] == 1, "DNS wire query encodes ID, RD flag, label length and A/IN question");
            byte[] wireAnswer = new byte[12]; wireAnswer[0] = 0x12; wireAnswer[1] = 0x34; wireAnswer[2] = 0x81; wireAnswer[3] = 0x80; wireAnswer[5] = 1;
            Check(DnsWireFormat.ResponseCode(wireAnswer, 0x1234) == 0, "matching DNS response with NOERROR is accepted");
            wireAnswer[0] = 0x99; Check(DnsWireFormat.ResponseCode(wireAnswer, 0x1234) == -1, "DNS response with another transaction ID is rejected");
            wireAnswer[0] = 0x12; wireAnswer[3] = 0x82; Check(DnsWireFormat.ResponseCode(wireAnswer, 0x1234) == 2, "DNS SERVFAIL response code is reported");
            Check(DnsDiagnosticsService.IsValidDohAnswer("{\"Status\":0,\"Answer\":[{\"name\":\"example.com.\",\"type\":1,\"TTL\":60,\"data\":\"93.184.216.34\"}]}"), "DoH JSON with an IPv4 A answer is accepted");
            Check(!DnsDiagnosticsService.IsValidDohAnswer("{\"Status\":2,\"Answer\":[]}") && !DnsDiagnosticsService.IsValidDohAnswer("not json") && !DnsDiagnosticsService.IsValidDohAnswer("{\"Status\":0,\"Answer\":[{\"type\":1,\"data\":\"not-an-ip\"}]}"), "failed or malformed DoH answers are rejected");
            var diagSvc = new DnsDiagnosticsService(new FakeDohHandler(), (title, server, token) => Task.FromResult(new DnsDiagnosticRow { Title = title + " · UDP 53", Endpoint = server + " · UDP/53", Ok = title == "Google DNS", LatencyMs = title == "Google DNS" ? 21 : 0, Status = title == "Google DNS" ? "отвечает" : "таймаут" }),
                (title, server, host, token) => Task.FromResult(new DnsDiagnosticRow { Title = title + " · DoT", Endpoint = server + " · DoT/853", IsDot = true, Ok = title == "Google DNS", LatencyMs = title == "Google DNS" ? 38 : 0, Status = title == "Google DNS" ? "отвечает" : "таймаут" }));
            var diagReport = await diagSvc.RunAsync(new DnsStatus());
            Check(diagReport.Rows.Count == 6 && diagReport.Rows.Count(r => r.IsDoh && r.Ok) == 1 && diagReport.Rows.Count(r => !r.IsDoh && !r.IsDot && r.Ok) == 1 && diagReport.Rows.Count(r => r.IsDot && r.Ok) == 1 && diagReport.AnyDohOk, "DNS diagnostics combines two DoH, two UDP and two DNS-over-TLS probes without mixing their counters");
            Check(diagReport.Summary.Contains("только один") && diagReport.Advice.Contains("Активный сетевой адаптер не найден"), "DNS diagnostics explains partial DoH availability and missing adapter");
            var diagFull = new DnsDiagnosticsService(new FakeDohHandler { CloudflareOk = true }, (title, server, token) => Task.FromResult(new DnsDiagnosticRow { Title = title, Ok = true, LatencyMs = 15, Status = "отвечает" }),
                (title, server, host, token) => Task.FromResult(new DnsDiagnosticRow { Title = title + " · DoT", IsDot = true, Ok = true, LatencyMs = 32, Status = "отвечает" }));
            var diagReportFull = await diagFull.RunAsync(new DnsStatus());
            Check(diagReportFull.Summary.StartsWith("Оба DoH-сервера отвечают") && diagReportFull.Summary.Contains("DNS-over-TLS") && diagReportFull.Summary.Contains("оба сервера отвечают") && diagReportFull.SummaryEn.Contains("both servers respond") && diagReport.Rows.Count(r => r.IsDot && !r.Ok) == 1, "DNS diagnostics reports both DoH providers healthy and separates full/partial DoT availability in Russian and English");

            // 6b. Persistent pause policy: timed deadlines, stable boot identifier and reboot expiry.
            var pauseNow = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
            string bootA = BypassPausePolicy.BootId(pauseNow, (long)TimeSpan.FromHours(5).TotalMilliseconds);
            string bootSameLater = BypassPausePolicy.BootId(pauseNow.AddMinutes(2), (long)TimeSpan.FromMinutes(302).TotalMilliseconds);
            string bootAfterReboot = BypassPausePolicy.BootId(pauseNow.AddHours(2), 30000);
            Check(bootA == bootSameLater && bootA != bootAfterReboot, "boot identifier is stable within one boot despite small clock drift and changes after reboot");
            var pauseSettings = new AppSettings();
            Check(BypassPausePolicy.Evaluate(pauseSettings, pauseNow, bootA).Mode == BypassPauseMode.None, "fresh settings have no pause");
            pauseSettings.BypassPauseUntilUtc = pauseNow.AddMinutes(15);
            pauseSettings.BypassPauseWindowsTaskScheduled = true;
            var timedPause = BypassPausePolicy.Evaluate(pauseSettings, pauseNow, bootA);
            Check(timedPause.IsActive && !timedPause.IsExpired && timedPause.Mode == BypassPauseMode.Timed && timedPause.ResumeAtUtc == pauseNow.AddMinutes(15) && timedPause.WindowsTaskScheduled, "timed pause is active until its absolute UTC deadline and exposes its Windows task marker");
            var expiredPause = BypassPausePolicy.Evaluate(pauseSettings, pauseNow.AddMinutes(15), bootA);
            Check(!expiredPause.IsActive && expiredPause.IsExpired && expiredPause.Mode == BypassPauseMode.Timed, "timed pause expires exactly at its deadline");
            BypassPausePolicy.Clear(pauseSettings); pauseSettings.BypassPausedUntilReboot = true; pauseSettings.BypassPauseBootId = bootA;
            var rebootPause = BypassPausePolicy.Evaluate(pauseSettings, pauseNow.AddMinutes(3), bootSameLater);
            Check(rebootPause.IsActive && rebootPause.Mode == BypassPauseMode.UntilReboot, "until-reboot pause survives application restart in the same Windows boot");
            var rebootExpired = BypassPausePolicy.Evaluate(pauseSettings, pauseNow.AddHours(2), bootAfterReboot);
            Check(!rebootExpired.IsActive && rebootExpired.IsExpired && rebootExpired.Mode == BypassPauseMode.UntilReboot, "until-reboot pause expires after Windows restarts");
            BypassPausePolicy.Clear(pauseSettings);
            Check(!pauseSettings.BypassPausedUntilReboot && pauseSettings.BypassPauseUntilUtc is null && pauseSettings.BypassPauseBootId == "" && !pauseSettings.BypassPauseWindowsTaskScheduled, "clearing pause removes every persisted marker");
            var pausedBackup = new AppSettings { BypassPausedUntilReboot = true, BypassPauseBootId = "old-boot", BypassPauseUntilUtc = pauseNow.AddHours(1) };
            var restoreTarget = new AppSettings();
            BackupService.ApplySettings(restoreTarget, pausedBackup);
            Check(!restoreTarget.BypassPausedUntilReboot && restoreTarget.BypassPauseBootId == "" && restoreTarget.BypassPauseUntilUtc is null, "restoring settings from backup never pauses the live bypass");

            // 6c. One-shot Windows task used when the GUI is fully closed. Pure command/script checks only.
            var resumeDeadline = pauseNow.AddMinutes(15);
            string resumeArg = PauseResumeScheduler.BuildArgument(resumeDeadline.Ticks);
            Check(resumeArg == "--resume-pause " + resumeDeadline.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), "scheduled resume argument carries the exact UTC deadline ticks");
            Check(PauseResumeScheduler.TryReadArgument(new[] { "--resume-pause", resumeDeadline.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) }, out long parsedTicks) && parsedTicks == resumeDeadline.Ticks, "scheduler argument is parsed back to the same deadline");
            Check(!PauseResumeScheduler.TryReadArgument(new[] { "--resume-pause", "-1" }, out _) && !PauseResumeScheduler.TryReadArgument(new[] { "--resume-pause", "abc" }, out _) && !PauseResumeScheduler.TryReadArgument(new[] { "--minimized", "--resume-pause", "123" }, out _) && !PauseResumeScheduler.TryReadArgument(Array.Empty<string>(), out _), "malformed or unrelated background resume arguments are rejected");
            string schedulerExe = @"C:\Users\O'Brien\Program Files\Zapret Control\ZapretControl.exe";
            string scheduleScript = PauseResumeScheduler.BuildRegisterScript(schedulerExe, resumeDeadline);
            Check(scheduleScript.Contains("Zapret Control - Resume Pause") && scheduleScript.Contains("C:\\Users\\O''Brien\\Program Files\\Zapret Control\\ZapretControl.exe") && scheduleScript.Contains("'--resume-pause " + resumeDeadline.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "'"), "scheduler script safely quotes executable path and hidden resume argument");
            Check(scheduleScript.Contains("-Once -At $at") && scheduleScript.Contains("2026-12-22T12:15:00.0000000Z") && scheduleScript.Contains("-LogonType Interactive -RunLevel Highest") && scheduleScript.Contains("-StartWhenAvailable") && scheduleScript.Contains("-ExecutionTimeLimit (New-TimeSpan -Minutes 2)") && scheduleScript.Contains("-MultipleInstances IgnoreNew") && scheduleScript.Contains("Register-ScheduledTask") && scheduleScript.Contains("-Force"), "scheduler task is one-shot, elevated, interactive, catch-up capable and bounded to two minutes");
            string cancelScript = PauseResumeScheduler.BuildUnregisterScript();
            Check(cancelScript.Contains("Get-ScheduledTask -TaskName $task") && cancelScript.Contains("Unregister-ScheduledTask -TaskName $task -Confirm:$false") && cancelScript.Contains("ZC_RESUME_TASK_ABSENT"), "scheduler cleanup is idempotent and reports missing task separately");

            // 6d. Optional Telegram proxy watchdog policy and settings round-trip.
            var proxyWatch = new TgProxyWatchdogPolicy();
            var watchNow = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
            Check(proxyWatch.Evaluate(false, false, false, watchNow) == TgProxyWatchdogDecision.None, "disabled Telegram watchdog takes no action");
            Check(proxyWatch.Evaluate(true, true, false, watchNow) == TgProxyWatchdogDecision.None && proxyWatch.Evaluate(true, false, true, watchNow) == TgProxyWatchdogDecision.None, "healthy or external Telegram proxy is never restarted");
            Check(proxyWatch.Evaluate(true, false, false, watchNow) == TgProxyWatchdogDecision.Restart, "crashed managed Telegram proxy requests a restart");
            for (int n = 0; n < TgProxyWatchdogPolicy.MaxRestarts; n++) proxyWatch.RecordRestart(watchNow.AddSeconds(n));
            Check(proxyWatch.AttemptsWithinWindow(watchNow.AddMinutes(1)) == 3 && proxyWatch.Evaluate(true, false, false, watchNow.AddMinutes(1)) == TgProxyWatchdogDecision.GiveUp, "fourth restart inside ten minutes is refused");
            Check(proxyWatch.Evaluate(true, false, false, watchNow.AddMinutes(10).AddSeconds(1)) == TgProxyWatchdogDecision.Restart, "restart budget recovers after the rolling window expires");
            proxyWatch.RecordRestart(watchNow.AddMinutes(11)); proxyWatch.Reset();
            Check(proxyWatch.AttemptsWithinWindow(watchNow.AddMinutes(11)) == 0, "explicit reset clears watchdog attempts");
            var watchBackup = new AppSettings { TgProxyWatchdogEnabled = true, LastTgProxyWatchdogResult = "old diagnostic text" };
            BackupService.ApplySettings(restoreTarget, watchBackup);
            Check(restoreTarget.TgProxyWatchdogEnabled && restoreTarget.LastTgProxyWatchdogResult == "", "settings backup restores the Telegram watchdog preference but not old diagnostic state");

            // 6e. Network-bound profiles: opaque stable keys, one enabled match, safe normalization and backup copies.
            string netKeyA = NetworkIdentityPolicy.Key("Cudy-A85C-5G", "80-af-ca-64-a8-5c", "192.168.10.1");
            string netKeySame = NetworkIdentityPolicy.Key(" cudy-a85c-5g ", "80:AF:CA:64:A8:5C", "10.0.0.1");
            string netKeyMacDiff = NetworkIdentityPolicy.Key("Cudy-A85C-5G", "80-AF-CA-64-A8-5D", "192.168.10.1");
            string netKeyIpFallback = NetworkIdentityPolicy.Key("Cudy-A85C-5G", "", "192.168.10.1");
            Check(netKeyA.Length == 24 && netKeyA == netKeySame && netKeyA != netKeyMacDiff && netKeyA != netKeyIpFallback && netKeyA != NetworkIdentityPolicy.Key("Other-WiFi", "80-AF-CA-64-A8-5C", "192.168.10.1"), "network key ignores case/MAC formatting but distinguishes router/profile");
            var ctxWifi = NetworkIdentityPolicy.Create("Cudy-A85C-5G", "Wi-Fi", "Intel Wireless 802.11ac", "Native 802.11", "80-af-ca-64-a8-5c", "192.168.10.1");
            var ctxEth = NetworkIdentityPolicy.Create("Office LAN", "Ethernet 2", "Intel Ethernet", "802.3", "", "10.10.0.1");
            Check(ctxWifi.Key == netKeyA && ctxWifi.InterfaceKind == "Wi-Fi" && ctxWifi.GatewayMac == "80:AF:CA:64:A8:5C" && ctxEth.InterfaceKind == "Ethernet" && ctxEth.Gateway == "10.10.0.1", "network context classifies Wi-Fi/Ethernet and preserves opaque key data");
            var profileHome = new NetworkProfile { Id = "home", Name = "Дом", NetworkKey = netKeyA, Enabled = true, StrategyFileName = "general.bat", EngineId = "modern-2.0.0" };
            var profileWork = new NetworkProfile { Id = "work", Name = "Работа", NetworkKey = netKeyMacDiff, Enabled = true };
            Check(NetworkProfilePolicy.Match(new[] { profileWork, profileHome }, netKeySame)?.Id == "home" && NetworkProfilePolicy.Match(new[] { profileWork }, netKeySame) is null, "only an enabled profile bound to the active network matches");
            profileHome.Enabled = false;
            Check(NetworkProfilePolicy.Match(new[] { profileHome }, netKeyA) is null, "disabled network profile never auto-applies");
            Check(NetworkProfilePolicy.NormalizeDnsMode("automatic") == "automatic" && NetworkProfilePolicy.NormalizeDnsMode("bad") == "keep" && NetworkProfilePolicy.NormalizeTelegramMode("START") == "start" && NetworkProfilePolicy.NormalizeTelegramMode(null) == "keep", "unknown DNS/Telegram profile policies fail safe to no change");
            var profileBackup = new AppSettings { NetworkProfilesEnabled = true, NetworkProfiles = new List<NetworkProfile> { new() { Id = "backup-home", Name = "Дом", NetworkKey = netKeyA, StrategyFileName = "general.bat", DnsMode = "automatic", TelegramMode = "stop", LastResult = "old" } } };
            BackupService.ApplySettings(restoreTarget, profileBackup);
            Check(restoreTarget.NetworkProfilesEnabled && restoreTarget.NetworkProfiles.Count == 1 && restoreTarget.NetworkProfiles[0].Name == "Дом" && restoreTarget.NetworkProfiles[0].DnsMode == "automatic" && restoreTarget.NetworkProfiles[0].TelegramMode == "stop" && restoreTarget.NetworkProfiles[0].LastResult == "" && !ReferenceEquals(restoreTarget.NetworkProfiles[0], profileBackup.NetworkProfiles[0]), "backup restores network profile definitions as private copies without old apply results");
            restoreTarget.NetworkProfiles[0].Name = "Изменено"; Check(profileBackup.NetworkProfiles[0].Name == "Дом", "restored network profiles do not alias backup objects");

            // 6f. Local quality history: strategy summaries and JSONL persistence/clear in an isolated temp directory.
            var historyT0 = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
            var histSamples = new[]
            {
                new QualitySample { TimestampUtc = historyT0, BypassRunning = true, Strategy = "a.bat", Reachable = 9, Total = 9, Score = 9, MaxScore = 9, LatencyMs = 100 },
                new QualitySample { TimestampUtc = historyT0.AddMinutes(5), BypassRunning = true, Strategy = "a.bat", Reachable = 7, Total = 9, Score = 6, MaxScore = 9, LatencyMs = 200 },
                new QualitySample { TimestampUtc = historyT0.AddMinutes(10), BypassRunning = false, Strategy = "b.bat", Reachable = 2, Total = 9, Score = 2, MaxScore = 9, LatencyMs = 50 },
            };
            var histSummary = ConnectionHistoryService.SummarizeByStrategy(histSamples);
            var sumA = histSummary.Single(x => x.Strategy == "a.bat"); var sumB = histSummary.Single(x => x.Strategy == "b.bat");
            Check(histSummary.Count == 2 && sumA.Samples == 2 && Math.Abs(sumA.AverageAvailabilityPercent - (100 + 66.6666667) / 2) < 0.01 && sumA.AverageLatencyMs == 150, "history strategy summary computes availability and latency only for successful running samples");
            Check(sumB.Samples == 1 && sumB.AverageLatencyMs == 0 && Math.Abs(sumB.AverageAvailabilityPercent - 22.2222222) < 0.01, "history excludes stopped-bypass latency from strategy comparison while retaining availability");
            string histRoot = Path.Combine(Path.GetTempPath(), "zc-history-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var histPaths = new AppPaths(histRoot); histPaths.EnsureDirectories(); var hist = new ConnectionHistoryService(histPaths, new LogService(histPaths.LogsDir));
                foreach (var sample in histSamples) hist.AddSample(sample);
                hist.AddEvent("telegram", "test recovery");
                var loaded = hist.LoadSamples(historyT0.AddMinutes(4));
                Check(loaded.Count == 2 && loaded[0].Strategy == "a.bat" && hist.LoadSamples().Count == 3, "history persists JSONL samples and filters by UTC time");
                Check(hist.LoadEvents().Count == 1 && hist.LoadEvents()[0].Text == "test recovery" && File.Exists(hist.EventsPath) && hist.SamplesPath.StartsWith(histPaths.ControlDir, StringComparison.OrdinalIgnoreCase), "history persists automation events locally under control/history");
                hist.Clear();
                Check(hist.LoadSamples().Count == 0 && hist.LoadEvents().Count == 0 && !File.Exists(hist.SamplesPath) && !File.Exists(hist.EventsPath), "clearing history removes stored samples and events");
            }
            finally { try { if (Directory.Exists(histRoot)) Directory.Delete(histRoot, true); } catch { } }

            // 6g. Community strategy exchange keeps only winws arguments and builds a clean launcher; checksum/engine/shell checks.
            string shareRoot = Path.Combine(Path.GetTempPath(), "zc-share-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(shareRoot);
            try
            {
                string originalBat = Path.Combine(shareRoot, "general-private.bat");
                File.WriteAllText(originalBat, "@echo off\r\nrem PRIVATE-COMMENT C:\\Users\\Taeno\\secret-folder\r\necho PRIVATE-ECHO\r\n\"%BIN%winws2.exe\" --wf-tcp=80 --dpi-desync=fake --dpi-desync-fake-tls=0x00\r\n", Encoding.UTF8);
                var shareEngine = new EngineInfo { Id = "modern-2.0.0", Version = "2.0.0", Name = "Zapret 2", Kind = EngineKind.Modern, RootPath = shareRoot, ExecutableName = "winws2.exe" };
                var shareDesc = new StrategyDescriptor { DisplayName = "Мой профиль", EngineId = shareEngine.Id, EngineVersion = shareEngine.Version, FileName = "general-private.bat", FilePath = originalBat, Description = "Личный тест", Tags = new() { "YouTube", "TCP" }, ProfileCount = 1 };
                var shareExported = StrategyShareService.Export(shareDesc, shareEngine, out string shareJson);
                Check(shareExported.Ok && shareJson.Contains("--wf-tcp=80") && shareJson.Contains("--dpi-desync=fake") && !shareJson.Contains("PRIVATE-COMMENT") && !shareJson.Contains("PRIVATE-ECHO") && !shareJson.Contains("secret-folder"), "community export extracts only winws arguments and metadata, not original batch text or local paths");
                var validated = StrategyShareService.Validate(shareJson, shareEngine, out var shareDoc);
                Check(validated.Ok && shareDoc is not null && shareDoc.FormatVersion == 1 && shareDoc.EngineId == shareEngine.Id, "community profile validates format, engine/version, metadata and checksum");
                var foreignEngine = new EngineInfo { Id = "classic-1.9.9d", Version = "1.9.9d", Name = "Zapret Classic", Kind = EngineKind.Classic, RootPath = shareRoot, ExecutableName = "winws.exe" };
                Check(!StrategyShareService.Validate(shareJson, foreignEngine, out _).Ok, "community profile is rejected for a different engine generation/version");
                string tampered = shareJson.Replace("--wf-tcp=80", "--wf-tcp=443"); Check(!StrategyShareService.Validate(tampered, shareEngine, out _).Ok, "modified community command fails the integrity checksum");
                var badShell = new SharedStrategyDocument { Title = "bad", EngineId = shareEngine.Id, EngineVersion = shareEngine.Version, CommandArgs = "--wf-tcp=80 & calc.exe", Sha256 = StrategyShareService.Hash("--wf-tcp=80 & calc.exe") };
                Check(!StrategyShareService.Validate(JsonSerializer.Serialize(badShell), shareEngine, out _).Ok, "community profile rejects shell metacharacters");
                var badMeta = new SharedStrategyDocument { Title = "bad meta", EngineId = shareEngine.Id, EngineVersion = shareEngine.Version, Description = null!, Tags = null!, CommandArgs = "--wf-tcp=80", Sha256 = StrategyShareService.Hash("--wf-tcp=80") };
                bool nullMetaRejected = false; try { nullMetaRejected = !StrategyShareService.Validate(JsonSerializer.Serialize(badMeta), shareEngine, out _).Ok; } catch { nullMetaRejected = false; }
                var badProfiles = new SharedStrategyDocument { Title = "bad profiles", EngineId = shareEngine.Id, EngineVersion = shareEngine.Version, Profiles = 1000, CommandArgs = "--wf-tcp=80", Sha256 = StrategyShareService.Hash("--wf-tcp=80") };
                Check(nullMetaRejected && !StrategyShareService.Validate(JsonSerializer.Serialize(badProfiles), shareEngine, out _).Ok, "community profile rejects explicit null metadata and unreasonable profile counts without throwing");
                var imported = StrategyShareService.Import(shareJson, shareEngine, out string importedFile, out string importedName);
                string importedText = File.Exists(importedFile) ? File.ReadAllText(importedFile) : "";
                Check(imported.Ok && importedName.StartsWith("general (SHARED - ") && importedName.EndsWith(".bat") && importedText.Contains("\"%BIN%winws2.exe\" --wf-tcp=80 --dpi-desync=fake") && !importedText.Contains("PRIVATE-") && !importedText.Contains("secret-folder") && !importedText.Contains("calc.exe"), "community import writes a clean general*.bat launcher without executing or copying untrusted shell lines");
                if (File.Exists(importedFile)) File.WriteAllText(importedFile, "SENTINEL-EXISTING-STRATEGY");
                var reimport = StrategyShareService.Import(shareJson, shareEngine, out _, out _);
                Check(!reimport.Ok && File.ReadAllText(importedFile) == "SENTINEL-EXISTING-STRATEGY" && reimport.Message.Contains("не перезаписывается"), "community import refuses to overwrite an existing strategy file, even with the same derived name");
            }
            finally { try { if (Directory.Exists(shareRoot)) Directory.Delete(shareRoot, true); } catch { } }

            // 6h. One-click quick modes: explicit assignment only, exact installed strategy resolution, clear/reset, backup copy.
            var qmSettings = new AppSettings();
            var qmEngine = new EngineInfo { Id = "modern-2.0.0", Version = "2.0.0", Name = "Zapret 2", Kind = EngineKind.Modern, RootPath = shareRoot, ExecutableName = "winws2.exe" };
            var qmOne = new StrategyDescriptor { DisplayName = "Game ALT", EngineId = qmEngine.Id, EngineVersion = qmEngine.Version, FileName = "general (ALT).bat" };
            var qmTwo = new StrategyDescriptor { DisplayName = "Video Simple", EngineId = qmEngine.Id, EngineVersion = qmEngine.Version, FileName = "general (SIMPLE FAKE).bat" };
            Check(QuickModePolicy.Assign(qmSettings, "games", qmEngine, qmOne).Ok && QuickModePolicy.Assign(qmSettings, "games", qmEngine, qmTwo).Ok && qmSettings.QuickModes.Count == 1, "quick mode assignment replaces the slot without duplicates");
            Check(QuickModePolicy.Resolve(qmSettings, "games", new[] { qmOne, qmTwo })?.FileName == qmTwo.FileName && QuickModePolicy.Resolve(qmSettings, "video", new[] { qmOne, qmTwo }) is null, "quick mode resolves only its explicitly assigned installed strategy and leaves other slots unassigned");
            Check(QuickModePolicy.Resolve(qmSettings, "games", new[] { qmOne }) is null && !QuickModePolicy.Assign(qmSettings, "unknown", qmEngine, qmOne).Ok, "quick mode fails closed when the strategy is missing and rejects unknown slots");
            QuickModePolicy.MarkUsed(qmSettings, "games"); var qmBackup = new AppSettings(); BackupService.ApplySettings(qmBackup, qmSettings);
            Check(qmBackup.QuickModes.Count == 1 && qmBackup.QuickModes[0].StrategyFileName == qmTwo.FileName && qmBackup.QuickModes[0] != qmSettings.QuickModes[0] && qmBackup.QuickModes[0].LastUsedUtc is null, "backup copies quick mode assignments by value without last-used timestamps");
            qmBackup.QuickModes[0].StrategyFileName = "changed"; Check(qmSettings.QuickModes[0].StrategyFileName == qmTwo.FileName && QuickModePolicy.Clear(qmSettings, "games") && qmSettings.QuickModes.Count == 0, "quick mode backup does not alias settings and clear removes the assignment");

            // 7. Tray icon variant follows bypass health and the optional watchdog alert.
            Check(TrayVisualPolicy.Resolve(false, false, false) == TrayVisualState.Stopped && TrayVisualPolicy.Resolve(false, true, true) == TrayVisualState.Stopped, "stopped bypass always selects the quiet themed tile");
            Check(TrayVisualPolicy.Resolve(true, true, false) == TrayVisualState.Running, "managed running service selects the filled accent tray tile");
            Check(TrayVisualPolicy.Resolve(true, false, false) == TrayVisualState.Attention, "bypass process outside the managed service shows the attention marker");
            Check(TrayVisualPolicy.Resolve(true, true, true) == TrayVisualState.Attention, "watchdog alert adds the attention marker while keeping bypass running");
        }
        catch (Exception ex) { Console.WriteLine("FAIL exception: " + ex); failed++; }
        finally { try { Directory.Delete(temp, true); } catch { } }
        Console.WriteLine(failed == 0 ? "ASSIST_TEST_OK" : $"ASSIST_TEST_FAILED {failed}");
        return failed == 0 ? 0 : 1;
    }
    case "startup-test":
    {
        // Elevated live check for packaging/QA, not part of the non-admin build test suite.
        if (args.Length < 3) { Console.WriteLine("Usage: ZapretControl.Tests startup-test enable|disable <absolute-exe-path>"); return 2; }
        bool enable = args[1].Equals("enable", StringComparison.OrdinalIgnoreCase);
        var result = StartupRegistration.SetEnabled(enable, args[2]);
        Console.WriteLine($"startup-test {(enable ? "enable" : "disable")}: ok={result.Ok} {result.Message}");
        Console.WriteLine($"taskRegistered={StartupRegistration.IsTaskRegistered()} legacyRunPresent={StartupRegistration.HasLegacyRunValue()}");
        return result.Ok ? 0 : 1;
    }
    default:
        Console.WriteLine("Usage: ZapretControl.Tests args | lists-test | core-test | assist-test | tgws-test");
        return 2;
}

internal sealed class FakeDohHandler : HttpMessageHandler
{
    public bool CloudflareOk { get; set; }
    private const string Good = "{\"Status\":0,\"Answer\":[{\"name\":\"example.com.\",\"type\":1,\"TTL\":60,\"data\":\"93.184.216.34\"}]}";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string host = request.RequestUri?.Host ?? "";
        if (host == "dns.google") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Good) });
        if (host == "cloudflare-dns.com")
            return Task.FromResult(new HttpResponseMessage(CloudflareOk ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable) { Content = new StringContent(CloudflareOk ? Good : "{}") });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

internal sealed class FakeGitHubHandler : HttpMessageHandler
{
    private readonly string _envelope;
    private byte[] _installer;
    public bool CorruptInstaller { get; set; }
    public bool AcceptAnonymous { get; set; }
    public List<string> Requests { get; } = new();
    public bool AllRequestsHadGoodAuth => Requests.Count > 0 && Requests.All(a => a == "Bearer good-token");
    public bool NoAuthorizationSent => Requests.Count > 0 && Requests.All(string.IsNullOrEmpty);
    public FakeGitHubHandler(string envelope, byte[] installer) { _envelope = envelope; _installer = installer; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string auth = request.Headers.Authorization?.ToString() ?? "";
        Requests.Add(auth);
        if (auth != "Bearer good-token" && !(AcceptAnonymous && string.IsNullOrEmpty(auth)))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"message\":\"Bad credentials\"}") });
        }
        string url = request.RequestUri?.ToString() ?? "";
        if (url.Contains("/releases?per_page=30"))
        {
            string assetBase = "https://api.github.test/asset";
            var release = new
            {
                tag_name = "v9.9.0", name = "Zapret Control 9.9.0", draft = false, prerelease = false,
                html_url = "https://github.test/trusted/private-repo/releases/tag/v9.9.0", published_at = "2026-12-20T00:00:00Z", body = "release body (unsigned, not trusted)",
                assets = new object[]
                {
                    new { name = SelfUpdateService.ManifestAssetName, url = assetBase + "/manifest", size = Encoding.UTF8.GetByteCount(_envelope) },
                    new { name = "ZapretControl_Setup_9.9.0.exe", url = assetBase + "/installer", size = _installer.Length },
                },
            };
            string json = JsonSerializer.Serialize(new[] { release });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
        if (url.EndsWith("/asset/manifest"))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_envelope) });
        if (url.EndsWith("/asset/installer"))
        {
            byte[] data = CorruptInstaller ? _installer.Select(b => (byte)(b ^ 0x5A)).ToArray() : _installer;
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            resp.Content.Headers.ContentLength = data.Length;
            return Task.FromResult(resp);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not found") });
    }
}
