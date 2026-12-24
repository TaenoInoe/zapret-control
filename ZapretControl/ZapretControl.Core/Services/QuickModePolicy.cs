using ZapretControl.Core.Models;

namespace ZapretControl.Core.Services;

/// <summary>Three explicit one-click strategy shortcuts. No auto-selection, DNS/Telegram changes or hidden toggles:
/// the owner assigns an existing strategy to a named slot and can clear it. Applying uses the normal service start workflow.</summary>
public static class QuickModePolicy
{
    public static readonly string[] Slots = { "games", "video", "minimum" };

    public static OperationResult Assign(AppSettings settings, string slot, EngineInfo engine, StrategyDescriptor strategy)
    {
        if (!Slots.Contains(slot, StringComparer.OrdinalIgnoreCase)) return OperationResult.Fail("Неизвестный быстрый режим.");
        if (!strategy.EngineId.Equals(engine.Id, StringComparison.OrdinalIgnoreCase) || !strategy.EngineVersion.Equals(engine.Version, StringComparison.OrdinalIgnoreCase)) return OperationResult.Fail("Стратегия не относится к выбранному ядру.");
        settings.QuickModes ??= new();
        var existing = settings.QuickModes.FirstOrDefault(m => m.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase));
        if (existing is null) { existing = new QuickMode { Slot = slot.ToLowerInvariant() }; settings.QuickModes.Add(existing); }
        existing.Slot = slot.ToLowerInvariant(); existing.EngineId = engine.Id; existing.StrategyFileName = strategy.FileName; existing.LastUsedUtc = null;
        return OperationResult.Good("Режим назначен.");
    }

    public static bool Clear(AppSettings settings, string slot)
    {
        settings.QuickModes ??= new();
        return settings.QuickModes.RemoveAll(m => m.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public static QuickMode? Find(AppSettings settings, string slot) => (settings.QuickModes ?? new()).FirstOrDefault(m => m.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolve only an installed strategy with the exact stored engine id and file name. Missing/renamed files fail closed.</summary>
    public static StrategyDescriptor? Resolve(AppSettings settings, string slot, IReadOnlyList<StrategyDescriptor> installed)
    {
        var mode = Find(settings, slot); if (mode is null) return null;
        return installed.FirstOrDefault(s => s.EngineId.Equals(mode.EngineId, StringComparison.OrdinalIgnoreCase) && s.FileName.Equals(mode.StrategyFileName, StringComparison.OrdinalIgnoreCase));
    }

    public static void MarkUsed(AppSettings settings, string slot) { var mode = Find(settings, slot); if (mode is not null) mode.LastUsedUtc = DateTime.UtcNow; }
}
