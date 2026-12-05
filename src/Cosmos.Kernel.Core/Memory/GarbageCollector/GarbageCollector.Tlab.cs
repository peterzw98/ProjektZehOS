// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory.GarbageCollector;

/// <summary>
/// Thread-Local Allocation Buffer (TLAB) management: refill, return, and per-thread context access.
/// </summary>
internal static unsafe partial class GarbageCollector
{
    /// <summary>
    /// Default TLAB size in bytes (8KB).
    /// </summary>
    private const uint TlabSize = 8192;

    /// <summary>
    /// Blocks of each size class a refill looks at for a full-size TLAB.
    /// </summary>
    /// <remarks>
    /// ZehOS patch gc-refill-scan-limit, see PATCHES.md. The class of <see cref="TlabSize"/> holds
    /// the blocks of 4097 to 8192 bytes, and the ones a sweep leaves there are nearly all smaller
    /// than a TLAB: every refill walked all of them, tens of thousands on a full heap, under the
    /// heap lock. A block missed here is not lost, <see cref="AllocLargestFromFreeListRaw"/> takes
    /// it before the heap grows.
    /// </remarks>
    private const uint TlabSearchLimit = 8;

    /// <summary>
    /// Bytes at the end of a small TLAB gap that <see cref="StampUnusedTlab"/> leaves as they are:
    /// the runtime header (objRef-4) of the object that follows the gap
    /// (ZehOS patch gc-tlab-gap-header, see PATCHES.md).
    /// </summary>
    internal const uint TlabGapHeaderSlotSize = 4;

    /// <summary>
    /// Returns a reference to the current thread's allocation context.
    /// Uses the scheduler's current thread when enabled, otherwise falls back to the static context.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref AllocContext GetCurrentAllocContext()
    {
        // SchedulerManager.IsRunning is false during early boot (before scheduler init),
        // so we safely fall back to the static context. CosmosFeatures.SchedulerEnabled
        // alone is a compile-time flag that doesn't guarantee _cpuStates is allocated.
        if (CosmosFeatures.SchedulerEnabled && SchedulerManager.IsRunning)
        {
            PerCpuState? cpuState = SchedulerManager.CurrentCpuState;
            if (cpuState?.CurrentThread is not null)
            {
                return ref cpuState.CurrentThread._allocContext;
            }
        }

        return ref s_fallbackAllocContext;
    }

    /// <summary>
    /// Refills a thread's TLAB from the GC heap (free list, then segment bump, then new segment).
    /// Returns the unused gap from the old TLAB to the free list before acquiring a new buffer.
    /// Under the heap lock: the free lists and the segments are shared by every CPU.
    /// </summary>
    /// <param name="ac">The allocation context to refill.</param>
    /// <param name="size">Minimum allocation size that must fit in the new TLAB.</param>
    /// <param name="mayCollect">Whether the caller collects and retries when the refill fails. Such a
    /// refill fails once <see cref="s_heapGrowthBudget"/> bytes were handed out since the last
    /// collection (ZehOS patch gc-freelist, see PATCHES.md).</param>
    /// <returns><c>true</c> if the TLAB was successfully refilled; otherwise, <c>false</c>.</returns>
    internal static bool RefillAllocContext(ref AllocContext ac, uint size, bool mayCollect = false)
    {
        using (s_heapLock.AcquireCollectorLock())
        {
            s_refillCount++;

            // Return unused portion of old TLAB
            StampUnusedTlab(ref ac);

            // ZehOS patch gc-freelist, see PATCHES.md: the budget is spent, the caller collects first
            if (mayCollect && s_allocatedSinceCollection >= s_heapGrowthBudget)
            {
                return false;
            }

            // Determine TLAB request size: at least the requested size, ideally TlabSize
            uint requestSize = size > TlabSize ? size : TlabSize;

            // Try free list first (raw variant — already zeroes memory). Only the full-size TLAB
            // is a wish the search may give up on; a larger request needs its size.
            void* buffer = AllocFromFreeListRaw(requestSize, requestSize > size ? TlabSearchLimit : uint.MaxValue);
            if (buffer != null)
            {
                return SetupTlab(ref ac, buffer, requestSize);
            }

            // ZehOS patch gc-freelist, see PATCHES.md: a free-list block of at least 1/32 TLAB
            // (256 bytes) before the bump space. With the bump space first, the small objects went into
            // the segment the large arrays had just opened while the room the sweep left lay unused:
            // every collection's survivors kept a few new segments, and the heap grew by about
            // 2 MiB per 10000 rounds of the sparse test. Smaller blocks follow the bump space as
            // before, so a refill does not take a TLAB of a few bytes while the segment has room.
            uint minSize = size > MinBlockSize ? size : MinBlockSize;
            uint minBeforeBump = minSize > TlabSize / 32 ? minSize : TlabSize / 32;
            buffer = AllocLargestFromFreeListRaw(minBeforeBump, out uint blockSize);
            if (buffer != null)
            {
                return SetupTlab(ref ac, buffer, blockSize);
            }

            // Try bump allocation from segments (raw variant — must zero)
            buffer = BumpAllocInSegmentRaw(s_lastSegment, requestSize);
            if (buffer != null)
            {
                MemoryOp.MemSet((byte*)buffer, 0, (int)requestSize);
                return SetupTlab(ref ac, buffer, requestSize);
            }

            // Fall back to the largest free-list block before growing the heap.
            // Post-sweep blocks are always smaller than TlabSize (gap stamps and
            // surviving objects cap them below 8192), so requiring a full-size
            // TLAB would leave every partially live segment's free space
            // unusable and burn a fresh segment per refill: one long-lived
            // 26-byte string then pins 3 pages forever.
            buffer = AllocLargestFromFreeListRaw(minSize, out blockSize);
            if (buffer != null)
            {
                return SetupTlab(ref ac, buffer, blockSize);
            }

            // Try slow path: walk segments, allocate new segment if needed
            buffer = AllocateObjectSlowRaw(requestSize);
            if (buffer != null)
            {
                MemoryOp.MemSet((byte*)buffer, 0, (int)requestSize);
                return SetupTlab(ref ac, buffer, requestSize);
            }

            // If full TlabSize failed but we only need `size`, try exact size
            if (requestSize > size)
            {
                buffer = AllocFromFreeListRaw(size, uint.MaxValue);
                if (buffer != null)
                {
                    return SetupTlab(ref ac, buffer, size);
                }

                buffer = AllocateObjectSlowRaw(size);
                if (buffer != null)
                {
                    MemoryOp.MemSet((byte*)buffer, 0, (int)size);
                    return SetupTlab(ref ac, buffer, size);
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Sets up a TLAB from an allocated buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SetupTlab(ref AllocContext ac, void* buffer, uint bufferSize)
    {
        // ZehOS patch gc-freelist, see PATCHES.md: every TLAB counts against the budget, whether it
        // came from a free list, a segment's bump space or a new segment
        s_allocatedSinceCollection += bufferSize;
        ac.AllocPtr = (byte*)buffer;
        ac.AllocLimit = (byte*)buffer + bufferSize;
        return true;
    }

    /// <summary>
    /// Returns a thread's TLAB to the GC heap under the heap lock: stamps the unused gap as a
    /// FreeBlock and resets the allocation pointers. For a thread reaped before it ran; a
    /// thread that exits goes through <see cref="RetireAllocContext"/>, which also keeps what
    /// it allocated in the total.
    /// </summary>
    /// <param name="ac">The allocation context to return.</param>
    public static void ReturnAllocContext(ref AllocContext ac)
    {
        using (s_heapLock.AcquireCollectorLock())
        {
            StampUnusedTlab(ref ac);
        }
    }

    /// <summary>
    /// Retires the allocation context of a thread that exits: adds what the thread allocated
    /// to the dead threads' share of the total, which <see cref="GetTotalAllocatedBytes"/> adds
    /// to the live threads' counts, and returns its TLAB. Under the heap lock.
    /// </summary>
    /// <param name="ac">The exiting thread's allocation context.</param>
    internal static void RetireAllocContext(ref AllocContext ac)
    {
        using (s_heapLock.AcquireCollectorLock())
        {
            s_deadThreadsAllocBytes += ac.AllocBytes + ac.AllocBytesUoh;
            ac.AllocBytes = 0;
            ac.AllocBytesUoh = 0;
            StampUnusedTlab(ref ac);
        }
    }

    /// <summary>
    /// Returns all live threads' TLABs to the GC heap. Called at the start of a collection,
    /// the world stopped and the heap lock held, so it stamps each TLAB directly.
    /// After this call, all threads have AllocPtr == AllocLimit == null and will refill on next alloc.
    /// </summary>
    internal static void ReturnAllAllocContexts()
    {
        if (CosmosFeatures.SchedulerEnabled)
        {
            SchedulerThread?[]? threads = SchedulerManager.Threads;
            if (threads is not null)
            {
                int count = SchedulerManager.ThreadCount;
                for (int i = 0; i < threads.Length && count > 0; i++)
                {
                    SchedulerThread? thread = threads[i];
                    if (thread is not null)
                    {
                        StampUnusedTlab(ref thread._allocContext);
                        count--;
                    }
                }
            }
        }

        StampUnusedTlab(ref s_fallbackAllocContext);
    }

    /// <summary>
    /// Stamps the unused portion of a TLAB [AllocPtr, AllocLimit) as a FreeBlock
    /// and adds it to the free list so it can be reused.
    /// </summary>
    private static void StampUnusedTlab(ref AllocContext ac)
    {
        if (ac.AllocPtr == null || ac.AllocLimit == null)
        {
            return;
        }

        // Canary for the alloc-path atomicity invariant (#382): an IRQ-interleaved
        // allocation used to leave AllocPtr past AllocLimit, which underflowed the
        // gap below into a ~4GB stamp. AllocObject now runs with interrupts
        // disabled, so this should never fire — if it does, drop the context
        // instead of stamping garbage and report it loudly.
        if (ac.AllocPtr > ac.AllocLimit)
        {
            Serial.WriteString("[TLAB] BUG Ptr>Limit ptr=");
            Serial.WriteHex((ulong)ac.AllocPtr);
            Serial.WriteString(" limit=");
            Serial.WriteHex((ulong)ac.AllocLimit);
            Serial.WriteString("\n");
            ac.AllocPtr = null;
            ac.AllocLimit = null;
            return;
        }

        uint gap = (uint)(ac.AllocLimit - ac.AllocPtr);
        if (gap >= MinBlockSize + ReservedHeaderSlotSize)
        {
            // Exclude the trailing header slot: for a TLAB carved from segment bump
            // space, the next bump allocation starts exactly at AllocLimit and its
            // runtime header (objRef-4) lands in the gap's last 4 bytes — a free
            // block must never own them (recycling would zero the stored value).
            gap -= ReservedHeaderSlotSize;
            SanitizeReservedHeaderSlot(ac.AllocPtr + gap);

            FreeBlock* freeBlock = (FreeBlock*)ac.AllocPtr;
            freeBlock->MethodTable = s_freeMethodTable;
            freeBlock->Size = (int)gap;
            freeBlock->Next = null;
            AddToFreeList(freeBlock, 't');
        }
        else if (gap > TlabGapHeaderSlotSize)
        {
            // Gap too small for a FreeBlock — zero it so sweep doesn't see
            // stale MethodTable pointers and break early. Except its last 4 bytes:
            // they are the runtime header (objRef-4) of the object at AllocLimit, which
            // for a TLAB carved from segment bump space is the first object of the next
            // TLAB, owned by another thread and possibly another CPU, and may hold its
            // sync index or hash (ZehOS patch gc-tlab-gap-header, see PATCHES.md). The
            // sweep reads the last word like a reserved header slot: low half zero.
            MemoryOp.MemSet(ac.AllocPtr, 0, (int)gap); // GEGENPROBE: alter Stand
        }

        // The gap now belongs to the free list (or is dead space) — the context
        // MUST forget it. RefillAllocContext stamps before trying to acquire a
        // new buffer; if every attempt fails it returns with the context intact,
        // and the subsequent Collect() → ReturnAllAllocContexts() would stamp
        // the SAME gap again. That second head-insert makes the free block point
        // at itself (block->Next = head = block), and the next free-list walk
        // spins forever with interrupts disabled: the "hang at [GC] Collection #1"
        // bug, when the fragmentation metrics at the top of Collect() still walked
        // the lists.
        ac.AllocPtr = null;
        ac.AllocLimit = null;
    }
}
