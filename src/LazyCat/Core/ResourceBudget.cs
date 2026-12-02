using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LazyCat.Core;

// Reservations include resources retained by displays and work still being cleaned up.
// Native libraries and worker processes retain their own hard limits as well.
public sealed class ResourceBudget(long limit)
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Ownership> ownership = new();
    // Metadata can be shared by reading order, directory views and navigation. Its
    // reservation follows the actual owner, rather than being released on navigation.
    public void Track(object owner, string category, long bytes)
    {
        lock (ownership) ownership.GetValue(owner, _ => new Ownership(Reserve(category, bytes)));
    }
    private sealed class Ownership(IDisposable reservation)
    {
        ~Ownership() { reservation.Dispose(); }
    }
    public static ResourceBudget Shared { get; } = new(DefaultLimit());
    private readonly object gate = new();
    private readonly Dictionary<string, long> categories = new();
    private long used;
    private bool pressure;
    private long sampled;
    public long Limit { get; } = limit > 0 ? limit : throw new ArgumentOutOfRangeException(nameof(limit));
    public long Used { get { lock (gate) return used; } }
    public IReadOnlyDictionary<string, long> Snapshot() { lock (gate) return new Dictionary<string, long>(categories); }
    public bool UnderPressure { get { lock (gate) return pressure || used >= Limit * 3 / 4; } }
    private static long DefaultLimit()
    {
        var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return Math.Clamp(available > 0 ? available / 4 : 512L << 20, 256L << 20, 1024L << 20);
    }
    public void SamplePressure()
    {
        var now = Environment.TickCount64;
        lock (gate)
        {
            if (now - sampled < 1000) return;
            sampled = now;
        }
        using var process = Process.GetCurrentProcess();
        if (OperatingSystem.IsWindows())
        {
            var state = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            // Unlike GC.GetGCMemoryInfo, this describes physical memory now.
            if (GlobalMemoryStatusEx(ref state)) UpdatePressure(state.Load, 100, process.WorkingSet64);
            else UpdatePressure(0, 0, process.WorkingSet64);
        }
        else if (OperatingSystem.IsMacOS() && MacMemoryPressure.TryRead(out var elevated))
        {
            UpdatePressure(elevated ? 100 : 0, 100, process.WorkingSet64);
        }
        else
        {
            var memory = GC.GetGCMemoryInfo();
            UpdatePressure(memory.MemoryLoadBytes, memory.HighMemoryLoadThresholdBytes, process.WorkingSet64);
        }
    }
    public void UpdatePressure(long load, long threshold, long workingSet)
    {
        lock (gate)
        {
            // Hysteresis prevents repeated stop/start around a single threshold.
            if (workingSet >= Limit * 2 || threshold > 0 && load >= threshold * 9 / 10) pressure = true;
            else if (workingSet < Limit * 3 / 2 && (threshold <= 0 || load < threshold * 4 / 5)) pressure = false;
        }
    }
    public Reservation Reserve(string category, long bytes, bool background = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        background |= ContentWorkScheduler.CurrentUrgency?.Priority == ContentWorkPriority.Prefetch;
        lock (gate)
        {
            if (bytes > Limit - used || background && (pressure || used + bytes > Limit * 3 / 4))
                throw new ResourceLimitException("当前资源预算不足，请关闭其他阅读内容或稍后重试。");
            used += bytes;
            categories[category] = categories.GetValueOrDefault(category) + bytes;
            return new Reservation(this, category, bytes, background);
        }
    }
    public sealed class Reservation : IDisposable
    {
        private ResourceBudget? owner;
        private readonly string category;
        private readonly bool background;
        private long bytes;
        internal Reservation(ResourceBudget owner, string category, long bytes, bool background)
        { this.owner = owner; this.category = category; this.bytes = bytes; this.background = background; }
        public void Resize(long size)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(size);
            var value = Volatile.Read(ref owner) ?? throw new ObjectDisposedException(nameof(Reservation));
            lock (value.gate)
            {
                if (!ReferenceEquals(owner, value)) throw new ObjectDisposedException(nameof(Reservation));
                var delta = size - bytes;
                if (delta > value.Limit - value.used || background && delta > 0 && (value.pressure || value.used + delta > value.Limit * 3 / 4))
                    throw new ResourceLimitException("当前资源预算不足，请关闭其他阅读内容或稍后重试。");
                value.used += delta; value.categories[category] += delta; bytes = size;
            }
        }
        public void Dispose()
        {
            var value = Interlocked.Exchange(ref owner, null);
            if (value is null) return;
            lock (value.gate) { value.used -= bytes; value.categories[category] -= bytes; }
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

public sealed class ResourceLimitException(string message) : IOException(message);
