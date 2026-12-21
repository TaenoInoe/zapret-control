using System.Diagnostics;
using System.Text;
using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

public sealed class AutotuneService
{
    private readonly LogService _log;
    private readonly BypassController _bypass;
    private readonly TargetProbeService _probe;
    private readonly EngineCatalog _catalog;
    private readonly StrategyVariantGenerator _generator = new();

    public AutotuneService(LogService log, BypassController bypass, TargetProbeService probe, EngineCatalog catalog)
    {
        _log = log; _bypass = bypass; _probe = probe; _catalog = catalog;
    }

    private sealed class PassResult
    {
        public double Score { get; set; }
        public double MaxScore { get; set; }
        public double LatencyMs { get; set; }
        public List<string> Failed { get; set; } = new();
        public List<ProbeOutcome> Outcomes { get; set; } = new();
    }

    private sealed class MeasureResult
    {
        public bool Launched { get; set; }
        public string Error { get; set; } = "";
        public List<PassResult> Passes { get; set; } = new();
        public double MedianScore => Passes.Count == 0 ? 0 : Median(Passes.Select(p => p.Score).ToList());
        public double AverageLatencyMs => Passes.Where(p => p.LatencyMs > 0).Select(p => p.LatencyMs).DefaultIfEmpty(0).Average();
        public double BestScore => Passes.Count == 0 ? 0 : Passes.Max(p => p.Score);
    }

    private sealed class LaunchHandle : IDisposable
    {
        public Process Process { get; init; } = null!;
        public Task<string> OutTask { get; init; } = null!;
        public Task<string> ErrTask { get; init; } = null!;
        public void Dispose()
        {
            try { if (!Process.HasExited) Process.Kill(true); } catch { }
            try { Process.WaitForExit(1500); } catch { }
            try { Process.Dispose(); } catch { }
        }
    }

    public async Task<AutotuneReport> RunAsync(AutotuneRequest request, IProgress<AutotuneUpdate>? progress, CancellationToken ct)
    {
        var report = new AutotuneReport { Started = DateTime.Now };
        void Log(string message, string level = "info")
        {
            progress?.Report(new AutotuneUpdate { Kind = AutotuneUpdateKind.Log, Message = message, Level = level });
            if (level == "error") _log.Error("ПОДБОР", message);
            else if (level == "success") _log.Success("ПОДБОР", message);
            else if (level == "warn") _log.Warn("ПОДБОР", message);
            else _log.Info("ПОДБОР", message);
        }
        var targets = request.Targets.Where(t => t.IsEnabled && !string.IsNullOrWhiteSpace(t.Url)).ToList();
        if (targets.Count == 0) { report.Message = "Не выбрано ни одной цели для проверки."; return report; }
        var engines = _bypass.Engines.Where(e => e.IsAvailable && request.EngineIds.Contains(e.Id)).ToList();
        var engineMap = engines.ToDictionary(e => e.Id, e => e);
        var settings = _bypass.Settings;
        var previousStrategy = _bypass.ResolveActive().Strategy;
        bool previousAuto = settings.ServiceAutoStart;
        var allCandidates = _bypass.ScanStrategies().Where(s => engineMap.ContainsKey(s.EngineId) && !s.IsCustom).ToList();
        if (allCandidates.Count == 0) { report.Message = "Не найдено ни одной встроенной стратегии для выбранных ядер."; return report; }
        var options = request.Options;
        double maxScore = targets.Sum(t => t.Weight);
        var temporaryFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allResults = new List<CandidateResult>();
        int variantsBuilt = 0;
        bool serviceActivated = false;
        double completed = 0;
        int totalEstimate = allCandidates.Count + Math.Min(options.Finalists, allCandidates.Count) * options.FinalistPasses
            + (request.GenerateVariants ? (options.MaxVariantsRound1 + (options.MaxRounds > 1 ? options.MaxVariantsRound2 : 0)) * options.VariantPasses : 0);
        void Progress(string stage, string detail, string? candidate = null)
        {
            progress?.Report(new AutotuneUpdate
            {
                Kind = AutotuneUpdateKind.Progress, Stage = stage, Detail = detail,
                Current = (int)Math.Round(completed), Total = totalEstimate,
                Percent = totalEstimate <= 0 ? 0 : Math.Clamp(completed / totalEstimate * 100.0, 0, 100),
                Message = candidate ?? "",
            });
        }
        void ReportCandidate(CandidateResult c, AutotuneUpdateKind kind = AutotuneUpdateKind.Candidate)
            => progress?.Report(new AutotuneUpdate { Kind = kind, Candidate = Clone(c) });

        async Task<bool> RestorePreviousAsync()
        {
            try
            {
                if (previousStrategy is null) return false;
                Log($"Возвращаю прежнюю стратегию: {previousStrategy.DisplayName}…");
                var r = await _bypass.InstallCoreAsync(previousStrategy, persist: false, autoStart: previousAuto).ConfigureAwait(false);
                if (!r.Ok) Log("Прежнюю стратегию вернуть не удалось: " + r.Message, "error");
                return r.Ok;
            }
            catch (Exception ex) { Log("Ошибка восстановления: " + ex.Message, "error"); return false; }
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            Log($"Подбор запущен · целей: {targets.Count} · стратегий: {allCandidates.Count} · режим: {options.Label}", "info");
            Progress("Подготовка", "Останавливаю текущую службу и освобождаю драйвер…");
            var del = await _bypass.Service.DeleteAsync(ct).ConfigureAwait(false);
            ServiceManager.KillAllEngines();
            await Task.Delay(450, ct).ConfigureAwait(false);
            if (!del.Ok) Log("Предупреждение службы: " + del.Message, "warn");

            // ── Этап 1: быстрый отсев ──────────────────────────────────────────────
            Log("═══ Этап 1 · отсев: один проход по каждой стратегии ═══");
            var byKey = new Dictionary<string, CandidateResult>(StringComparer.OrdinalIgnoreCase);
            var launchFailures = 0;
            var successCount = 0;
            for (int i = 0; i < allCandidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var s = allCandidates[i];
                var engine = engineMap[s.EngineId];
                var cr = new CandidateResult
                {
                    Key = s.Key, EngineId = s.EngineId, EngineLabel = $"{engine.Name} {engine.Version}", StrategyFile = s.FileName,
                    DisplayName = s.DisplayName, MaxScore = maxScore, Status = "Запуск…",
                };
                allResults.Add(cr); byKey[cr.Key] = cr;
                Progress("Отсев стратегий", $"{i + 1} из {allCandidates.Count} · {engine.Name} · {s.FileName}", s.FileName);
                ReportCandidate(cr);
                Log($"[{i + 1}/{allCandidates.Count}] {engine.Name} {engine.Version} · {s.DisplayName}");
                var mr = await MeasureStrategyAsync(s, engine, targets, 1, request.TimeoutMs, ct).ConfigureAwait(false);
                ApplyMeasure(cr, mr, screening: true);
                if (!mr.Launched)
                {
                    launchFailures++;
                    Log($"  ✗ не запустилась: {ShortError(mr.Error)}", "warn");
                }
                else
                {
                    successCount++;
                    Log($"  {cr.Score:0}/{maxScore:0} · {cr.Details}", mr.MedianScore > 0 ? "info" : "warn");
                }
                ReportCandidate(cr);
                completed += 1;
                if (launchFailures >= 5 && successCount == 0)
                {
                    Log("Пять стратегий подряд не запустились — подбор остановлен, чтобы не тратить время.", "error");
                    report.Message = "Ни одна стратегия не запустилась. Проверьте журнал и целостность ядра.";
                    await RestorePreviousAsync().ConfigureAwait(false);
                    report.Finished = DateTime.Now; report.Results = allResults;
                    progress?.Report(new AutotuneUpdate { Kind = AutotuneUpdateKind.Completed, Message = report.Message, Percent = 100 });
                    return report;
                }
            }

            // ── Этап 2: финалисты ──────────────────────────────────────────────────
            var ranked = allResults.Where(r => !r.LaunchFailed && r.Runs > 0).OrderByDescending(r => r.Score).ThenBy(r => r.LatencyMs).ToList();
            var finalists = ranked.Where(r => r.MedianScore > 0 || r.Score > 0).Take(options.Finalists).ToList();
            if (finalists.Count == 0)
            {
                report.Message = "Ни одна стратегия не прошла проверку. Проверьте интернет, DNS и выбранные цели.";
                Log(report.Message, "error");
                await RestorePreviousAsync().ConfigureAwait(false);
                completed = totalEstimate; Progress("Завершено", report.Message);
                report.Finished = DateTime.Now; report.Results = allResults;
                progress?.Report(new AutotuneUpdate { Kind = AutotuneUpdateKind.Completed, Message = report.Message, Percent = 100 });
                return report;
            }
            Log("", "info");
            Log($"═══ Этап 2 · финалисты: {options.FinalistPasses} прохода, медиана ═══");
            var finalistResults = new List<CandidateResult>();
            int fi = 0;
            foreach (var cr in finalists)
            {
                ct.ThrowIfCancellationRequested();
                fi++;
                var s = allCandidates.First(x => x.Key.Equals(cr.Key, StringComparison.OrdinalIgnoreCase));
                var engine = engineMap[s.EngineId];
                cr.Status = "Финалист…"; cr.Score = 0; cr.MedianScore = 0;
                Progress("Финалисты", $"{fi} из {finalists.Count} · {options.FinalistPasses} прохода · {s.FileName}", s.FileName);
                ReportCandidate(cr);
                Log($"[финал {fi}/{finalists.Count}] {engine.Name} · {s.FileName}");
                var mr = await MeasureStrategyAsync(s, engine, targets, options.FinalistPasses, request.TimeoutMs, ct).ConfigureAwait(false);
                ApplyMeasure(cr, mr, screening: false);
                if (!mr.Launched) Log("  ✗ не удалось перезапустить: " + ShortError(mr.Error), "warn");
                else
                {
                    Log($"  ★ медиана {cr.MedianScore:0}/{maxScore:0} · {cr.Details}", "info");
                    finalistResults.Add(cr);
                }
                ReportCandidate(cr);
                completed += options.FinalistPasses;
            }
            if (finalistResults.Count == 0) throw new InvalidOperationException("Ни один финалист не прошёл повторный запуск.");
            var currentBest = finalistResults.OrderByDescending(r => r.MedianScore).ThenBy(r => r.LatencyMs).First();
            var winnerDesc = allCandidates.First(x => x.Key.Equals(currentBest.Key, StringComparison.OrdinalIgnoreCase));
            Log($"Текущий лидер: {winnerDesc.FileName} · медиана {currentBest.MedianScore:0}/{maxScore:0}", "success");

            // ── Этап 3: сборка личных вариантов ────────────────────────────────────
            var seenRaw = new HashSet<string>(StringComparer.Ordinal);
            int currentRound = 0;
            if (request.GenerateVariants)
            {
                var deadline = DateTime.Now.AddSeconds(request.BudgetSeconds);
                for (int round = 1; round <= options.MaxRounds; round++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DateTime.Now >= deadline) { Log("Бюджет времени сборки исчерпан — перехожу к запуску лидера.", "warn"); break; }
                    var baseEngine = engineMap[winnerDesc.EngineId];
                    int maxVariants = round == 1 ? options.MaxVariantsRound1 : options.MaxVariantsRound2;
                    List<GeneratedVariant> variants;
                    try { variants = _generator.Generate(winnerDesc, baseEngine, round, maxVariants, seenRaw); }
                    catch (Exception ex) { Log("Не удалось собрать варианты: " + ex.Message, "error"); break; }
                    if (variants.Count == 0) { Log("Больше идей для новых вариантов нет — сборка завершена.", "info"); break; }
                    currentRound = round;
                    variantsBuilt += variants.Count;
                    Log("", "info");
                    Log($"═══ Этап 3 · раунд {round}: собрано {variants.Count} вариантов от «{winnerDesc.DisplayName}» ═══", "info");
                    foreach (var v in variants) temporaryFiles.Add(v.FilePath);
                    CandidateResult? roundBest = null;
                    StrategyDescriptor? roundBestDesc = null;
                    for (int vi = 0; vi < variants.Count; vi++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (DateTime.Now >= deadline) { Log("Бюджет времени сборки исчерпан.", "warn"); break; }
                        var v = variants[vi];
                        var vd = new StrategyDescriptor
                        {
                            EngineId = baseEngine.Id, EngineName = baseEngine.Name, EngineVersion = baseEngine.Version, Kind = baseEngine.Kind,
                            FileName = v.FileName, FilePath = v.FilePath, DisplayName = $"Вариант {round}.{vi + 1}", IsCustom = true,
                        };
                        var cr = new CandidateResult
                        {
                            Key = $"variant|{v.FileName}", EngineId = baseEngine.Id, EngineLabel = $"{baseEngine.Name} {baseEngine.Version}",
                            StrategyFile = v.FileName, DisplayName = $"Вариант {round}.{vi + 1}", IsVariant = true,
                            VariantLabel = v.Label, MaxScore = maxScore, Status = "Сборка → проверка",
                        };
                        allResults.Add(cr); byKey[cr.Key] = cr;
                        Progress("Сборка вариантов", $"раунд {round} · вариант {vi + 1}/{variants.Count} · {v.Label}", v.Label);
                        ReportCandidate(cr);
                        Log($"[раунд {round}, {vi + 1}/{variants.Count}] {v.Label}");
                        var mr = await MeasureStrategyAsync(vd, baseEngine, targets, options.VariantPasses, request.TimeoutMs, ct).ConfigureAwait(false);
                        ApplyMeasure(cr, mr, screening: false);
                        if (!mr.Launched) Log("  ✗ вариант не запустился: " + ShortError(mr.Error), "warn");
                        else Log($"  ↳ медиана {cr.MedianScore:0}/{maxScore:0} · {cr.Details}", "info");
                        ReportCandidate(cr);
                        completed += options.VariantPasses;
                        if (mr.Launched && mr.Passes.Count > 0 && (roundBest is null || IsBetterWithinRound(cr, roundBest)))
                        { roundBest = cr; roundBestDesc = vd; }
                    }
                    if (roundBest is not null && roundBestDesc is not null && ShouldPromote(roundBest, currentBest))
                    {
                        string why = roundBest.MedianScore > currentBest.MedianScore ? "точнее" : "не уступает по оценке, отклик в пределах погрешности";
                        Log($"↗ раунд {round}: вариант «{roundBest.VariantLabel}» {why} ({roundBest.MedianScore:0} против {currentBest.MedianScore:0}, {roundBest.LatencyMs:0} против {currentBest.LatencyMs:0} мс)", "success");
                        currentBest = roundBest; winnerDesc = roundBestDesc;
                    }
                    else { Log($"Раунд {round}: улучшения нет — сборка остановлена.", "info"); break; }
                }
            }

            // If a generated variant won, save it as a permanent normal launcher.
            if (winnerDesc.IsCustom && temporaryFiles.Contains(winnerDesc.FilePath))
            {
                var wEngine = engineMap[winnerDesc.EngineId];
                var raw = CommandBuilder.ExtractRawArguments(File.ReadAllText(winnerDesc.FilePath, Encoding.UTF8), wEngine.ExecutableName)
                    ?? throw new InvalidOperationException("Не удалось сохранить собранную стратегию: пустые аргументы.");
                string note = $"{DateTime.Now:yyyy-MM-dd HH:mm} · база {Path.GetFileName(winnerDesc.FileName)} · {currentBest.VariantLabel} · {currentBest.MedianScore:0}/{maxScore:0}";
                StrategyVariantGenerator.BuildSavedWinner(wEngine.RootPath, wEngine, raw, note);
                DeleteTemporary(temporaryFiles); temporaryFiles.Clear();
                var refreshed = _bypass.ScanStrategies();
                winnerDesc = _catalog.Find(refreshed, winnerDesc.EngineId, "general (MY-BEST).bat")
                    ?? throw new InvalidOperationException("Сохранённая стратегия MY-BEST не найдена после сборки.");
                currentBest.DisplayName = "MY-BEST";
                currentBest.VariantLabel = "сохранена как личная";
            }

            // ── Этап 4: установить победителя автоматической службой ────────────────
            Progress("Запуск победителя", $"{winnerDesc.EngineName} {winnerDesc.EngineVersion} · {winnerDesc.FileName}");
            Log("", "info");
            Log($"🏆 Победитель: {winnerDesc.DisplayName} · {winnerDesc.EngineName} {winnerDesc.EngineVersion} · медиана {currentBest.MedianScore:0}/{maxScore:0}", "success");
            DeleteTemporary(temporaryFiles); temporaryFiles.Clear();
            var install = await _bypass.InstallCoreAsync(winnerDesc, persist: true, autoStart: true).ConfigureAwait(false);
            if (!install.Ok)
            {
                report.Message = "Победитель найден, но службу запустить не удалось: " + install.Message;
                Log(report.Message, "error");
                await RestorePreviousAsync().ConfigureAwait(false);
            }
            else
            {
                report.Success = true;
                report.Activated = true;
                serviceActivated = true;
                report.Message = "Подбор завершён. Победитель запущен как автоматическая служба Windows.";
                Log(report.Message, "success");
            }
            report.Winner = winnerDesc;
            report.VariantsBuilt = variantsBuilt;
            report.Results = allResults.OrderByDescending(r => r.MedianScore > 0 ? r.MedianScore : r.Score).ToList();
            report.Finished = DateTime.Now;
            completed = Math.Max(completed, totalEstimate);
            progress?.Report(new AutotuneUpdate
            {
                Kind = AutotuneUpdateKind.Completed, Stage = "Готово", Detail = report.Winner?.DisplayName ?? "",
                Message = report.Message, Percent = 100, Current = totalEstimate, Total = totalEstimate,
            });
            return report;
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true; report.Message = "Подбор отменён. Возвращаю прежнюю стратегию…";
            Log("Подбор отменён пользователем.", "warn");
            DeleteTemporary(temporaryFiles);
            ServiceManager.KillAllEngines();
            await Task.Delay(300).ConfigureAwait(false);
            bool restored = await RestorePreviousAsync().ConfigureAwait(false);
            report.Message = restored ? "Подбор отменён. Прежняя стратегия снова работает." : "Подбор отменён. Прежнюю стратегию вернуть не удалось.";
            report.Finished = DateTime.Now; report.Results = allResults;
            progress?.Report(new AutotuneUpdate { Kind = AutotuneUpdateKind.Completed, Stage = "Отменено", Message = report.Message, Percent = 100 });
            return report;
        }
        catch (Exception ex)
        {
            report.Message = "Ошибка подбора: " + ex.Message;
            Log(report.Message, "error"); _log.Error("ПОДБОР", ex.ToString());
            DeleteTemporary(temporaryFiles);
            ServiceManager.KillAllEngines();
            await Task.Delay(300).ConfigureAwait(false);
            await RestorePreviousAsync().ConfigureAwait(false);
            report.Finished = DateTime.Now; report.Results = allResults;
            progress?.Report(new AutotuneUpdate { Kind = AutotuneUpdateKind.Completed, Stage = "Ошибка", Message = report.Message, Percent = 100 });
            return report;
        }
        finally
        {
            // Once the winning Windows service is activated its engine MUST stay alive.
            if (!serviceActivated) ServiceManager.KillAllEngines();
            DeleteTemporary(temporaryFiles);
        }
    }

    private static void DeleteTemporary(IEnumerable<string> files)
    {
        foreach (var f in files.ToList())
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }

    private static bool IsBetterWithinRound(CandidateResult a, CandidateResult b)
    {
        if (a.MedianScore != b.MedianScore) return a.MedianScore > b.MedianScore;
        if (a.LaunchFailed != b.LaunchFailed) return !a.LaunchFailed;
        return a.LatencyMs > 0 && b.LatencyMs > 0 && a.LatencyMs < b.LatencyMs;
    }

    private static bool ShouldPromote(CandidateResult challenger, CandidateResult incumbent)
    {
        if (challenger.MedianScore != incumbent.MedianScore) return challenger.MedianScore > incumbent.MedianScore;
        if (challenger.LaunchFailed) return false;
        // Coverage is equal. A tuned variant is kept as the personal champion when it is not
        // slower by more than measurement noise (3%); lower latency is always preferred.
        return challenger.LatencyMs > 0 && incumbent.LatencyMs > 0 && challenger.LatencyMs <= incumbent.LatencyMs * 1.03;
    }

    private async Task<MeasureResult> MeasureStrategyAsync(StrategyDescriptor strategy, EngineInfo engine, IReadOnlyList<ProbeTarget> targets, int passes, int timeoutMs, CancellationToken ct)
    {
        var result = new MeasureResult();
        LaunchHandle? handle = null;
        try
        {
            string exe, args;
            try { (exe, args) = CommandBuilder.Build(strategy, engine); }
            catch (Exception ex) { result.Error = ex.Message; return result; }
            var psi = new ProcessStartInfo
            {
                FileName = exe, Arguments = args, WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            var p = new Process { StartInfo = psi };
            try
            {
                if (!p.Start()) { result.Error = "Process.Start вернул false"; return result; }
            }
            catch (Exception ex) { result.Error = ex.Message; p.Dispose(); return result; }
            handle = new LaunchHandle { Process = p, OutTask = p.StandardOutput.ReadToEndAsync(), ErrTask = p.StandardError.ReadToEndAsync() };
            await Task.Delay(850, ct).ConfigureAwait(false);
            if (p.HasExited)
            {
                string err = await SafeText(handle.ErrTask).ConfigureAwait(false) + " " + await SafeText(handle.OutTask).ConfigureAwait(false);
                result.Error = $"процесс завершился с кодом {p.ExitCode}. {Trim(err, 300)}";
                return result;
            }
            result.Launched = true;
            for (int pass = 0; pass < passes; pass++)
            {
                ct.ThrowIfCancellationRequested();
                // Independent socket per probe avoids stale keep-alive connections after a strategy switch.
                var outcomes = await _probe.MeasureAsync(targets, timeoutMs, ct).ConfigureAwait(false);
                var pr = new PassResult { Outcomes = outcomes };
                pr.MaxScore = outcomes.Sum(o => o.Weight);
                pr.Score = outcomes.Where(o => o.Ok).Sum(o => o.Weight);
                pr.Failed = outcomes.Where(o => !o.Ok).Select(o => o.Title).ToList();
                var lat = outcomes.Where(o => o.Ok).Select(o => (double)o.LatencyMs).ToList();
                pr.LatencyMs = lat.Count > 0 ? lat.Average() : 0;
                result.Passes.Add(pr);
                if (pass + 1 < passes)
                {
                    if (p.HasExited)
                    {
                        result.Error = "процесс завершился во время проверки: " + Trim(await SafeText(handle.ErrTask).ConfigureAwait(false), 200);
                        break;
                    }
                    await Task.Delay(350, ct).ConfigureAwait(false);
                }
            }
            return result;
        }
        finally
        {
            if (handle is not null)
            {
                try { if (!handle.Process.HasExited) handle.Process.Kill(true); } catch { }
                try { await handle.Process.WaitForExitAsync(new CancellationTokenSource(1500).Token).ConfigureAwait(false); } catch { }
                // Let WinDivert release its filter handles before a different strategy starts.
                await Task.Delay(260).ConfigureAwait(false);
                try { handle.Process.Dispose(); } catch { }
            }
            ServiceManager.KillAllEngines();
        }
    }

    private async Task<string> SafeText(Task<string> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false); } catch { return ""; }
    }

    private static string Trim(string text, int max) => text.Length <= max ? text.Trim() : text[..max].Trim() + "…";
    private static string ShortError(string e) => string.IsNullOrWhiteSpace(e) ? "неизвестная ошибка" : Trim(e, 180);
    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var a = values.OrderBy(x => x).ToList();
        return a.Count % 2 == 1 ? a[a.Count / 2] : (a[a.Count / 2 - 1] + a[a.Count / 2]) / 2.0;
    }

    private static void ApplyMeasure(CandidateResult cr, MeasureResult mr, bool screening)
    {
        cr.Runs = mr.Passes.Count;
        if (!mr.Launched || mr.Passes.Count == 0)
        {
            cr.LaunchFailed = true; cr.Status = "Не запустилась"; cr.Details = ShortError(mr.Error); cr.Score = 0; cr.MedianScore = 0;
            return;
        }
        cr.MedianScore = mr.MedianScore;
        cr.Score = screening ? mr.MedianScore : mr.BestScore;
        cr.LatencyMs = mr.AverageLatencyMs;
        cr.LaunchFailed = false;
        cr.Status = screening ? "Отсев" : (cr.IsVariant ? "Вариант" : "Финалист");
        var last = mr.Passes[^1];
        var failed = new HashSet<string>(last.Failed);
        foreach (var pass in mr.Passes.SkipLast(1)) { /* report targets missing in the final pass */ }
        cr.FailedTargets = last.Failed.ToList();
        string runsText = mr.Passes.Count > 1 ? $" · проходы [{string.Join(", ", mr.Passes.Select(p => p.Score.ToString("0")))}]" : "";
        string failText = last.Failed.Count > 0 ? " · нет: " + string.Join(", ", last.Failed.Take(3)) : " · все цели отвечают";
        cr.Details = $"{cr.MedianScore:0}/{cr.MaxScore:0}{runsText}{failText}";
    }

    private static CandidateResult Clone(CandidateResult c) => new()
    {
        Key = c.Key, EngineId = c.EngineId, EngineLabel = c.EngineLabel, StrategyFile = c.StrategyFile, DisplayName = c.DisplayName,
        IsVariant = c.IsVariant, VariantLabel = c.VariantLabel, MaxScore = c.MaxScore, Score = c.Score, MedianScore = c.MedianScore,
        Status = c.Status, Details = c.Details, LatencyMs = c.LatencyMs, Runs = c.Runs, LaunchFailed = c.LaunchFailed,
        FailedTargets = c.FailedTargets.ToList(),
    };
}
