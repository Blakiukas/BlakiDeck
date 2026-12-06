using System.Windows;
using static Ekrano_valdymas.SystemMonitorWidget;
namespace Ekrano_valdymas;

internal static class SensorFootprints
{
    // Outer cell bounds in DIPs, including the card margin. WPF size sweep across all six catalogs.
    internal static Size Minimum(MetricKind kind,string? view)=>kind switch
    {
        MetricKind.CodexFiveHour when view=="full" => new(108, 88),
        MetricKind.CodexFiveHour => new(112, 84),
        MetricKind.CpuCoreLoad when view=="wide" => new(144, 88),
        MetricKind.CpuCoreLoad => new(136, 88),
        MetricKind.CpuEffectiveClock => new(176, 76),
        MetricKind.CpuFan => new(100, 76),
        MetricKind.CpuLoad when view=="full" => new(388, 76),
        MetricKind.CpuLoad => new(100, 76),
        MetricKind.CpuPower => new(112, 76),
        MetricKind.CpuPump => new(104, 76),
        MetricKind.CpuStatus => new(308, 132),
        MetricKind.CpuTemperature => new(100, 76),
        MetricKind.CpuVoltage => new(124, 76),
        MetricKind.DiskHealth => new(148, 100),
        MetricKind.DiskRead => new(104, 100),
        MetricKind.DiskStatus => new(300, 136),
        MetricKind.DiskTemperature => new(148, 100),
        MetricKind.DiskWear => new(148, 100),
        MetricKind.DiskWrite => new(112, 100),
        MetricKind.FrameAnalysis => new(544, 72),
        MetricKind.FrameApp => new(96, 76),
        MetricKind.FrameCpuBusy => new(100, 76),
        MetricKind.FrameDisplayed => new(132, 84),
        MetricKind.FrameGeneration => new(292, 48),
        MetricKind.FrameGpuBusy => new(100, 76),
        MetricKind.FrameLow01 => new(100, 76),
        MetricKind.FrameLow1 => new(88, 76),
        MetricKind.FrameTime => new(204, 84),
        MetricKind.GameFrames => new(560, 232),
        MetricKind.GpuClock => new(108, 76),
        MetricKind.GpuFan => new(100, 76),
        MetricKind.GpuHotspot => new(128, 76),
        MetricKind.GpuLoad when view=="full" => new(384, 76),
        MetricKind.GpuLoad => new(100, 76),
        MetricKind.GpuPower => new(112, 76),
        MetricKind.GpuPump => new(104, 76),
        MetricKind.GpuStatus => new(408, 148),
        MetricKind.GpuTemperature => new(100, 76),
        MetricKind.GpuVoltage => new(124, 76),
        MetricKind.HardwareSensor when view=="wide" => new(168, 100),
        MetricKind.HardwareSensor when view=="full" => new(364, 100),
        MetricKind.HardwareSensor => new(144, 100),
        MetricKind.MemoryLoad => new(104, 76),
        MetricKind.MemoryUsed => new(132, 76),
        MetricKind.Network when view=="full" => new(244, 76),
        MetricKind.Network => new(128, 76),
        MetricKind.SystemReadings => new(288, 140),
        MetricKind.VramUsed => new(92, 72),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
