using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory.Heap;

namespace Cosmos.Kernel.Core.Memory;

/// <summary>
/// a basic page allocator
/// </summary>
internal static unsafe class PageAllocator
{
    /// <summary>
    /// Native Intel page size.
    /// </summary>
    /// <remarks><list type="bullet">
    /// <item>x86 Page Size: 4k, 2m (PAE only), 4m.</item>
    /// <item>x64 Page Size: 4k, 2m</item>
    /// </list></remarks>
    public const ulong PageSize = 4096;

    /// <summary>Default Limine Higher Half Direct Map (HHDM) offset used when no HHDM response is available (virt = phys + offset). Public so drivers translating HHDM aliases for DMA share the same base.</summary>
    public const ulong DefaultHhdmOffset = AddressSpace.KernelSpaceStart;

    /// <summary>Bytes per kilobyte; applied once for KB and twice for MB conversions in diagnostics.</summary>
    private const ulong BytesPerKilobyte = 1024;

    /// <summary>First physical address a device with 32-bit addresses cannot reach.</summary>
    private const ulong FourGiB = 1UL << 32;

    /// <summary>
    /// Smallest region of the memory map that joins the largest one. Firmware leaves small usable
    /// pieces between its tables and below 1 MiB; they bring next to nothing.
    /// </summary>
    // ZehOS patch ram-regionen, see PATCHES.md
    private const ulong MinExtraRegionBytes = 16UL << 20;

    /// <summary>The RAT takes at most this fraction of the largest region, which holds it.</summary>
    // ZehOS patch ram-regionen, see PATCHES.md
    private const ulong MaxRatShare = 16;

    /// <summary>Arbitrary marker byte written and read back to verify the RAT memory is writable.</summary>
    private const byte RatWriteTestValue = 123;

    /// <summary>
    /// Start of area usable for heap, and also start of heap.
    /// </summary>
    public static byte* RamStart;

    /// <summary>
    /// Number of pages in the heap: the usable regions together, the RAT's own pages included,
    /// the holes between the regions not.
    /// </summary>
    public static ulong TotalPageCount;

    /// <summary>
    /// Number of pages which are currently not in use
    /// </summary>
    public static ulong FreePageCount => s_lowZone.FreePages + s_highZone.FreePages;

    /// <summary>
    /// Pointer to the RAT.
    /// </summary>
    /// <remarks>
    /// One entry per page from <see cref="RamStart"/> to <see cref="HeapEnd"/>, the holes between
    /// the usable regions included (<see cref="PageType.Hole"/>).
    /// Stored at the end of the largest region.
    /// </remarks>
    // We need a pointer as the RAT can move around in future with dynamic RAM etc.
    private static byte* s_mRAT;

    /// <summary>
    /// Virtual address of the RAT base (one byte per page).
    /// </summary>
    public static ulong RatAddress => (ulong)s_mRAT;

    /// <summary>
    /// Number of RAT entries: the pages from the first usable region to the end of the last one,
    /// holes included.
    /// </summary>
    private static ulong s_ratEntries;

    /// <summary>
    /// Pointer to end of the heap, the end of its last usable region.
    /// </summary>
    public static byte* HeapEnd => RamStart + s_ratEntries * PageSize;

    /// <summary>
    /// A range of RAT entries with the starting points of its searches. A run never spans two zones.
    /// </summary>
    // ZehOS patch ram-regionen, see PATCHES.md
    private struct RatZone
    {
        /// <summary>First RAT index of the zone.</summary>
        public ulong Start;

        /// <summary>RAT index after the last one of the zone; equal to <see cref="Start"/> when it is empty.</summary>
        public ulong End;

        /// <summary>
        /// RAT index where the search for a single page or a small run starts: no page of the zone
        /// below it is empty, as <see cref="AllocPages"/> moves it past the page (or the small run
        /// starting at it) it takes and <see cref="Free(uint)"/> back to a page it frees.
        /// </summary>
        public ulong SinglePageHint;

        /// <summary>
        /// RAT index below which the search for a large run of pages (more than
        /// <see cref="SmallRunPages"/>) starts: the first page of the last large run
        /// taken, or above it when a run above it was freed since. Empty runs too short for a request
        /// can lie above it, so a search that finds nothing below it scans the whole zone.
        /// </summary>
        public ulong RunHint;

        /// <summary>Empty pages of the zone.</summary>
        public ulong FreePages;

        /// <summary>
        /// Length of the shortest run a search did not find since the last page was freed: the zone
        /// has none of this length or longer. <see cref="ulong.MaxValue"/> when nothing is known.
        /// With it a full zone costs the allocations from the other one no search.
        /// </summary>
        public ulong FailedRun;
    }

    /// <summary>
    /// The pages below 4 GiB. Used last, so that they stay free for devices with 32-bit addresses
    /// as long as there is any other memory.
    /// </summary>
    private static RatZone s_lowZone;

    /// <summary>
    /// The pages from 4 GiB up. The hole below 4 GiB, where the devices have their windows, is in
    /// neither zone: no search has to cross it.
    /// </summary>
    private static RatZone s_highZone;

    /// <summary>
    /// Largest run of pages that is taken from the bottom of the RAT, first fit, like single pages;
    /// larger runs are taken from the top. Sixteen pages are the smallest garbage collector segment
    /// (<c>GCSegmentManager.MinSegmentPages</c>). Searched from the top as well, these segments
    /// filled the holes large arrays left when they died, and the free memory fell apart into runs
    /// too short for the next large array: in a 512 MiB guest an 8 MiB array failed with 287 MiB
    /// free and no free run longer than 7 MiB.
    /// </summary>
    // ZehOS patch page-alloc-split, see PATCHES.md
    private const ulong SmallRunPages = 16;

    /// <summary>
    /// Guards the RAT and <see cref="FreePageCount"/> in <see cref="AllocPages"/>
    /// and <see cref="Free(uint)"/>. IRQ-safe because the masked heap and
    /// preemptible driver threads both allocate pages; one of the three locks
    /// the collector counts (<see cref="Scheduler.SpinLock.AcquireCollectorLock"/>).
    /// Held over RAT reads
    /// and writes only: anything under it that allocates or throws would
    /// re-enter <see cref="AllocPages"/> with interrupts masked and spin on
    /// itself. Plain zeroed static data, so it works from the first
    /// allocation in <see cref="InitializeHeap"/>, before any thread exists.
    /// </summary>
    private static Scheduler.SpinLock s_ratLock;

    /// <summary>
    /// Size of heap: its pages without those of the RAT and without holes.
    /// </summary>
    public static ulong RamSize;

    /// <summary>
    /// Convert virtual address to physical address for Higher Half Kernel mapping.
    /// Subtracts the Limine HHDM offset when the address is an HHDM alias;
    /// passes through values that look already-physical. Kernel-image
    /// addresses (statics, stack, code — the top-2GiB window) are higher-half
    /// but NOT HHDM aliases: subtracting the offset from one fabricates a
    /// garbage physical address, and a device DMA aimed at it corrupts
    /// whatever lives there. Those are rejected loudly instead — callers
    /// that need DMA from static data must copy it to a heap buffer first.
    /// </summary>
    /// <param name="virtualAddress">Virtual address to convert</param>
    /// <returns>Physical address</returns>
    public static ulong VirtualToPhysical(ulong virtualAddress)
    {
        if (virtualAddress >= AddressSpace.KernelImageWindow)
        {
            Serial.WriteString("[PageAllocator] ERROR: VirtualToPhysical(0x");
            Serial.WriteHex(virtualAddress);
            Serial.WriteString(") is a kernel-image address, not an HHDM alias\n");
            throw new ArgumentOutOfRangeException(nameof(virtualAddress),
                "Kernel-image addresses have no HHDM alias; copy to a heap buffer for DMA.");
        }

        ulong hhdmOffset = AddressSpace.HhdmOffset;
        if (virtualAddress >= hhdmOffset)
        {
            return virtualAddress - hhdmOffset;
        }
        return virtualAddress;
    }

    /// <summary>
    /// Whether the physical range that starts at <paramref name="physicalBase"/>
    /// and spans <paramref name="length"/> bytes overlaps the heap's pages, for
    /// the driver kit to refuse a device window over kernel memory. A window in a
    /// hole between two usable regions overlaps none.
    /// </summary>
    /// <param name="physicalBase">Physical address of the first byte.</param>
    /// <param name="length">Length in bytes.</param>
    public static bool OverlapsHeap(ulong physicalBase, ulong length)
    {
        ulong heapPhysical = VirtualToPhysical((ulong)RamStart);
        ulong heapPhysicalEnd = heapPhysical + s_ratEntries * PageSize;
        if (physicalBase >= heapPhysicalEnd || physicalBase + length <= heapPhysical)
        {
            return false;
        }

        // ZehOS patch ram-regionen, see PATCHES.md
        ulong first = (Math.Max(physicalBase, heapPhysical) - heapPhysical) / PageSize;
        ulong end = (Math.Min(physicalBase + length, heapPhysicalEnd) - heapPhysical + PageSize - 1) / PageSize;
        for (ulong i = first; i < end; i++)
        {
            if (s_mRAT[i] != (byte)PageType.Hole)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Check if an address is in a usable memory region according to Limine memory map
    /// </summary>
    /// <param name="address">Virtual address to check</param>
    /// <param name="size">Size of the region</param>
    /// <returns>True if the region is usable, false otherwise</returns>
    private static bool IsUsableMemoryRegion(byte* address, ulong size)
    {
        if (Limine.MemoryMap.Response == null)
        {
            Serial.WriteString("[PageAllocator] Warning: No memory map available, assuming usable\n");
            return true;
        }

        ulong virtualAddressStart = (ulong)address;
        ulong virtualAddressEnd = virtualAddressStart + size;

        // Convert virtual addresses to physical addresses for comparison with memory map
        ulong physicalAddressStart = VirtualToPhysical(virtualAddressStart);
        ulong physicalAddressEnd = VirtualToPhysical(virtualAddressEnd);

        Serial.WriteString("[PageAllocator] Checking virtual 0x");
        Serial.WriteHex(virtualAddressStart);
        Serial.WriteString(" -> physical 0x");
        Serial.WriteHex(physicalAddressStart);
        Serial.WriteString("\n");

        bool foundMatch = false;
        for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
        {
            LimineMemmapEntry* entry = Limine.MemoryMap.Response->Entries[i];
            ulong entryStart = (ulong)entry->Base;
            ulong entryEnd = entryStart + entry->Length;

            // Check if our physical allocation overlaps with this memory region
            if (physicalAddressStart < entryEnd && physicalAddressEnd > entryStart)
            {
                foundMatch = true;
                Serial.WriteString("[PageAllocator] Physical region 0x");
                Serial.WriteHex(physicalAddressStart);
                Serial.WriteString("-0x");
                Serial.WriteHex(physicalAddressEnd);
                Serial.WriteString(" overlaps with entry ");
                Serial.WriteNumber(i);
                Serial.WriteString(" (0x");
                Serial.WriteHex(entryStart);
                Serial.WriteString("-0x");
                Serial.WriteHex(entryEnd);
                Serial.WriteString(") type: ");
                Serial.WriteNumber((uint)entry->Type);
                Serial.WriteString("\n");

                // Only allow allocation in usable memory
                if (entry->Type != LimineMemmapType.Usable)
                {
                    Serial.WriteString("[PageAllocator] ERROR: Attempting to allocate in non-usable memory region!\n");
                    return false;
                }
            }
        }

        if (!foundMatch)
        {
            Serial.WriteString("[PageAllocator] ERROR: Physical address 0x");
            Serial.WriteHex(physicalAddressStart);
            Serial.WriteString(" not found in any usable memory map entry!\n");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Init RAT based on Limine memory map usable regions only.
    /// This follows the Cosmos OS memory structure with RAT at the END of heap.
    /// </summary>
    /// <param name="aStartPtr">A pointer to the start of the heap (ignored, we use memory map).</param>
    /// <param name="aSize">A heap size hint (ignored, we use memory map).</param>
    /// <exception cref="Exception">Thrown if:
    /// <list type="bullet">
    /// <item>No usable memory found.</item>
    /// <item>RAM start or size is not page aligned.</item>
    /// </list>
    /// </exception>
    public static void InitializeHeap(byte* aStartPtr, ulong aSize)
    {
        Serial.WriteString("[PageAllocator] Initializing heap using Limine memory map...\n");

        // Find the largest usable memory region for our heap
        byte* usableStart = null;
        ulong usableSize = 0;

        if (Limine.MemoryMap.Response != null)
        {
            Serial.WriteString("[PageAllocator] Memory map detected with ");
            Serial.WriteNumber(Limine.MemoryMap.Response->EntryCount);
            Serial.WriteString(" entries:\n");

            // Display all memory map entries for debugging
            for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
            {
                LimineMemmapEntry* entry = Limine.MemoryMap.Response->Entries[i];
                Serial.WriteString("[MemMap] Entry ");
                Serial.WriteNumber(i);
                Serial.WriteString(": 0x");
                Serial.WriteHex((ulong)entry->Base);
                Serial.WriteString(" - 0x");
                Serial.WriteHex((ulong)entry->Base + entry->Length);
                Serial.WriteString(" (");
                Serial.WriteNumber(entry->Length / BytesPerKilobyte / BytesPerKilobyte);
                Serial.WriteString(" MB) Type: ");
                Serial.WriteNumber((uint)entry->Type);

                // Add type name for clarity
                switch (entry->Type)
                {
                    case LimineMemmapType.Usable:
                        Serial.WriteString(" (Usable)");
                        break;
                    case LimineMemmapType.Reserved:
                        Serial.WriteString(" (Reserved)");
                        break;
                    case LimineMemmapType.AcpiReclaimable:
                        Serial.WriteString(" (ACPI Reclaimable)");
                        break;
                    case LimineMemmapType.AcpiNvs:
                        Serial.WriteString(" (ACPI NVS)");
                        break;
                    case LimineMemmapType.BadMemory:
                        Serial.WriteString(" (Bad Memory)");
                        break;
                    case LimineMemmapType.BootloaderReclaimable:
                        Serial.WriteString(" (Bootloader Reclaimable)");
                        break;
                    case LimineMemmapType.KernelAndModules:
                        Serial.WriteString(" (Kernel and Modules)");
                        break;
                    case LimineMemmapType.Framebuffer:
                        Serial.WriteString(" (Framebuffer)");
                        break;
                    default:
                        Serial.WriteString(" (Unknown)");
                        break;
                }
                Serial.WriteString("\n");
            }

            Serial.WriteString("[PageAllocator] Searching for largest safe usable memory region...\n");

            // First, collect all protected regions (kernel, framebuffer, etc.)
            ulong kernelStart = 0;
            ulong kernelEnd = 0;
            ulong framebufferStart = 0;
            ulong framebufferEnd = 0;

            for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
            {
                LimineMemmapEntry* entry = Limine.MemoryMap.Response->Entries[i];

                if (entry->Type == LimineMemmapType.KernelAndModules)
                {
                    kernelStart = (ulong)entry->Base;
                    kernelEnd = (ulong)entry->Base + entry->Length;
                    Serial.WriteString("[PageAllocator] Protected: Kernel/Modules 0x");
                    Serial.WriteHex(kernelStart);
                    Serial.WriteString(" - 0x");
                    Serial.WriteHex(kernelEnd);
                    Serial.WriteString(" (");
                    Serial.WriteNumber((kernelEnd - kernelStart) / BytesPerKilobyte / BytesPerKilobyte);
                    Serial.WriteString(" MB)\n");
                }
                else if (entry->Type == LimineMemmapType.Framebuffer)
                {
                    framebufferStart = (ulong)entry->Base;
                    framebufferEnd = (ulong)entry->Base + entry->Length;
                    Serial.WriteString("[PageAllocator] Protected: Framebuffer 0x");
                    Serial.WriteHex(framebufferStart);
                    Serial.WriteString(" - 0x");
                    Serial.WriteHex(framebufferEnd);
                    Serial.WriteString(" (");
                    Serial.WriteNumber((framebufferEnd - framebufferStart) / BytesPerKilobyte / BytesPerKilobyte);
                    Serial.WriteString(" MB)\n");
                }
            }

            // Find the LARGEST usable memory region that doesn't conflict with protected areas
            // Following Cosmos convention: avoid kernel, framebuffer, and other protected regions
            for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
            {
                LimineMemmapEntry* entry = Limine.MemoryMap.Response->Entries[i];
                if (entry->Type == LimineMemmapType.Usable)
                {
                    ulong physStart = (ulong)entry->Base;
                    ulong physEnd = physStart + entry->Length;

                    // ARM64 note: Check if higher-half mapping is enabled
                    // If Limine already provides virtual addresses, don't add offset
                    // x64 Limine uses higher-half, ARM64 might use direct mapping
                    ulong virtualStart;
#if ARCH_ARM64
                    // ARM64: Use physical addresses directly (identity mapping)
                    virtualStart = physStart;
                    Serial.WriteString("[PageAllocator] ARM64: Using identity mapping (phys == virt)\n");
#else
                    // x64: Use higher-half mapping
                    virtualStart = physStart + DefaultHhdmOffset;
#endif
                    ulong entrySize = entry->Length;

                    Serial.WriteString("[PageAllocator] Evaluating region: phys 0x");
                    Serial.WriteHex(physStart);
                    Serial.WriteString(" - 0x");
                    Serial.WriteHex(physEnd);
                    Serial.WriteString(" (");
                    Serial.WriteNumber(entrySize / BytesPerKilobyte / BytesPerKilobyte);
                    Serial.WriteString(" MB)");

                    // Check if this region overlaps with kernel/modules
                    bool overlapsKernel = false;
                    if (kernelStart > 0 && kernelEnd > 0)
                    {
                        // Regions overlap if one starts before the other ends
                        if (physStart < kernelEnd && physEnd > kernelStart)
                        {
                            overlapsKernel = true;
                            Serial.WriteString(" [OVERLAPS KERNEL]");
                        }
                    }

                    // Check if this region overlaps with framebuffer
                    bool overlapsFramebuffer = false;
                    if (framebufferStart > 0 && framebufferEnd > 0)
                    {
                        if (physStart < framebufferEnd && physEnd > framebufferStart)
                        {
                            overlapsFramebuffer = true;
                            Serial.WriteString(" [OVERLAPS FRAMEBUFFER]");
                        }
                    }

                    Serial.WriteString("\n");

                    // Skip regions that overlap with protected areas
                    if (overlapsKernel || overlapsFramebuffer)
                    {
                        Serial.WriteString("[PageAllocator] ⚠ Region overlaps protected memory, skipping\n");
                        continue;
                    }

                    // Use the largest safe usable region
                    if (entrySize > usableSize)
                    {
                        usableStart = (byte*)virtualStart;
                        usableSize = entrySize;

                        Serial.WriteString("[PageAllocator] ✓ Best candidate so far: ");
                        Serial.WriteNumber(usableSize / BytesPerKilobyte / BytesPerKilobyte);
                        Serial.WriteString(" MB\n");
                    }
                }
            }
        }

        if (usableStart == null || usableSize == 0)
        {
            Serial.WriteString("[PageAllocator] ERROR: No usable memory found in memory map!\n");
            throw new Exception("No usable memory found in Limine memory map");
        }

        Serial.WriteString("[PageAllocator] Selected largest usable region:\n");
        Serial.WriteString("  Start (virt): 0x");
        Serial.WriteHex((ulong)usableStart);
        Serial.WriteString("\n  Size: ");
        Serial.WriteNumber(usableSize / BytesPerKilobyte / BytesPerKilobyte);
        Serial.WriteString(" MB (");
        Serial.WriteNumber(usableSize);
        Serial.WriteString(" bytes)\n");

        // Check alignment
        if ((ulong)usableStart % PageSize != 0)
        {
            // Align start up to next page boundary
            ulong offset = PageSize - ((ulong)usableStart % PageSize);
            usableStart += offset;
            usableSize -= offset;
            Serial.WriteString("[PageAllocator] Aligned start to page boundary: 0x");
            Serial.WriteHex((ulong)usableStart);
            Serial.WriteString("\n");
        }

        if (usableSize % PageSize != 0)
        {
            // Align size down to page boundary
            usableSize = (usableSize / PageSize) * PageSize;
            Serial.WriteString("[PageAllocator] Aligned size to page boundary: ");
            Serial.WriteNumber(usableSize);
            Serial.WriteString(" bytes\n");
        }

        // ZehOS patch ram-regionen, see PATCHES.md
        // The heap spans every large usable region, not only the largest one; what lies between
        // them stays a hole.
        byte* spanStart = usableStart;
        byte* spanEnd = usableStart + usableSize;
#if !ARCH_ARM64
        // x64 only: Limine's HHDM maps every region there, the identity map used on ARM64 need not.
        for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
        {
            if (!TryGetExtraRegion(i, out byte* regionStart, out byte* regionEnd))
            {
                continue;
            }

            byte* newStart = regionStart < spanStart ? regionStart : spanStart;
            byte* newEnd = regionEnd > spanEnd ? regionEnd : spanEnd;

            // A region far away makes the RAT longer by a byte per page of the gap: left out when
            // it costs more than half of what it brings, or the RAT gets too large for its region.
            ulong ratGrowth = ((ulong)(newEnd - newStart) - (ulong)(spanEnd - spanStart)) / PageSize;
            if (ratGrowth <= (ulong)(regionEnd - regionStart) / 2 &&
                (ulong)(newEnd - newStart) / PageSize <= usableSize / MaxRatShare)
            {
                spanStart = newStart;
                spanEnd = newEnd;
            }
        }
#endif

        // RAT needs 1 byte per page of the span
        s_ratEntries = (ulong)(spanEnd - spanStart) / PageSize;
        ulong xRatPageCount = (s_ratEntries - 1) / PageSize + 1;
        ulong xRatTotalSize = xRatPageCount * PageSize;

        // The RAT is at the end of the largest region
        s_mRAT = usableStart + usableSize - xRatTotalSize;
        RamStart = spanStart;

        // Sanity checks
        if (s_mRAT < usableStart)
        {
            throw new Exception("RAT is before heap start - invalid memory layout!");
        }
        if ((ulong)s_mRAT % PageSize != 0)
        {
            throw new Exception("RAT is not page-aligned!");
        }

        // Everything is a hole until a usable region says otherwise
        for (ulong i = 0; i < s_ratEntries; i++)
        {
            s_mRAT[i] = (byte)PageType.Hole;
        }

        TotalPageCount = 0;
        AddRegion(usableStart, usableStart + usableSize);
#if !ARCH_ARM64
        for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
        {
            if (TryGetExtraRegion(i, out byte* regionStart, out byte* regionEnd) &&
                regionStart >= spanStart && regionEnd <= spanEnd && regionStart != usableStart)
            {
                AddRegion(regionStart, regionEnd);
            }
        }
#endif

        // Mark the RAT pages themselves as PageAllocator type
        ulong ratStartPage = (ulong)(s_mRAT - RamStart) / PageSize;
        for (ulong i = 0; i < xRatPageCount; i++)
        {
            s_mRAT[ratStartPage + i] = (byte)PageType.PageAllocator;
        }

        InitializeZones();
        RamSize = FreePageCount * PageSize;

        Serial.WriteString("[PageAllocator] Memory layout:\n  RamStart (heap): 0x");
        Serial.WriteHex((ulong)RamStart);
        Serial.WriteString("\n  Heap end: 0x");
        Serial.WriteHex((ulong)HeapEnd);
        Serial.WriteString("\n  RAT location: 0x");
        Serial.WriteHex((ulong)s_mRAT);
        Serial.WriteString(" (");
        Serial.WriteNumber(xRatTotalSize / BytesPerKilobyte);
        Serial.WriteString(" KB)\n  Pages below 4 GiB: ");
        Serial.WriteNumber(s_lowZone.End - s_lowZone.Start);
        Serial.WriteString(", above: ");
        Serial.WriteNumber(s_highZone.End - s_highZone.Start);
        Serial.WriteString(" (with small holes)\n  Heap size: ");
        Serial.WriteNumber(RamSize / BytesPerKilobyte / BytesPerKilobyte);
        Serial.WriteString(" MB\n");

        Serial.WriteString("[PageAllocator] Heap initialization complete!\n");
        Serial.WriteString("  Total pages: ");
        Serial.WriteNumber(TotalPageCount);
        Serial.WriteString("\n  Free pages: ");
        Serial.WriteNumber(FreePageCount);
        Serial.WriteString("\n  Usable heap: ");
        Serial.WriteNumber(FreePageCount * PageSize / BytesPerKilobyte / BytesPerKilobyte);
        Serial.WriteString(" MB\n");

        // Test RAT is writable
        Serial.WriteString("[PageAllocator] Testing RAT write access...\n");
        byte testValue = s_mRAT[0];
        s_mRAT[0] = RatWriteTestValue;
        if (s_mRAT[0] != RatWriteTestValue)
        {
            Serial.WriteString("[PageAllocator] ERROR: RAT is not writable!\n");
            throw new Exception("RAT memory is not writable!");
        }
        s_mRAT[0] = testValue; // Restore
        Serial.WriteString("[PageAllocator] RAT write test passed\n");

        // Initialize small heap
        Serial.WriteString("[PageAllocator] Initializing SmallHeap...\n");
        SmallHeap.Init();
    }

#if !ARCH_ARM64
    /// <summary>
    /// The usable region of memory map entry <paramref name="index"/>, when it is large enough to
    /// join the heap.
    /// </summary>
    /// <param name="index">Index of the memory map entry.</param>
    /// <param name="start">Virtual address of the first page.</param>
    /// <param name="end">Virtual address after the last page.</param>
    /// <returns>
    /// False when the entry is not usable memory, is smaller than <see cref="MinExtraRegionBytes"/>
    /// or overlaps an entry that is not usable.
    /// </returns>
    // ZehOS patch ram-regionen, see PATCHES.md
    private static bool TryGetExtraRegion(ulong index, out byte* start, out byte* end)
    {
        LimineMemmapEntry* region = Limine.MemoryMap.Response->Entries[index];
        ulong physStart = ((ulong)region->Base + PageSize - 1) / PageSize * PageSize;
        ulong physEnd = ((ulong)region->Base + region->Length) / PageSize * PageSize;
        start = (byte*)(physStart + DefaultHhdmOffset);
        end = (byte*)(physEnd + DefaultHhdmOffset);
        if (region->Type != LimineMemmapType.Usable || physEnd < physStart + MinExtraRegionBytes)
        {
            return false;
        }

        for (ulong i = 0; i < Limine.MemoryMap.Response->EntryCount; i++)
        {
            LimineMemmapEntry* other = Limine.MemoryMap.Response->Entries[i];
            if (other->Type != LimineMemmapType.Usable &&
                (ulong)other->Base < physEnd && (ulong)other->Base + other->Length > physStart)
            {
                return false;
            }
        }

        return true;
    }
#endif

    /// <summary>Turns the pages of a usable region from holes into empty pages.</summary>
    /// <param name="start">Virtual address of the first page.</param>
    /// <param name="end">Virtual address after the last page.</param>
    // ZehOS patch ram-regionen, see PATCHES.md
    private static void AddRegion(byte* start, byte* end)
    {
        Serial.WriteString("[PageAllocator] Heap region: 0x");
        Serial.WriteHex((ulong)start);
        Serial.WriteString(" - 0x");
        Serial.WriteHex((ulong)end);
        Serial.WriteString("\n");

        ulong first = (ulong)(start - RamStart) / PageSize;
        ulong count = (ulong)(end - start) / PageSize;
        for (ulong i = 0; i < count; i++)
        {
            s_mRAT[first + i] = (byte)PageType.Empty;
        }

        TotalPageCount += count;
    }

    /// <summary>Splits the RAT at 4 GiB into the two zones and leaves the hole between them out of both.</summary>
    // ZehOS patch ram-regionen, see PATCHES.md
    private static void InitializeZones()
    {
        ulong physicalStart = VirtualToPhysical((ulong)RamStart);
        ulong split = physicalStart >= FourGiB ? 0 : Math.Min((FourGiB - physicalStart) / PageSize, s_ratEntries);

        ulong lowEnd = split;
        while (lowEnd > 0 && s_mRAT[lowEnd - 1] == (byte)PageType.Hole)
        {
            lowEnd--;
        }

        ulong highStart = split;
        while (highStart < s_ratEntries && s_mRAT[highStart] == (byte)PageType.Hole)
        {
            highStart++;
        }

        s_lowZone = NewZone(0, lowEnd);
        s_highZone = NewZone(highStart, s_ratEntries);
    }

    private static RatZone NewZone(ulong start, ulong end)
    {
        ulong freePages = 0;
        for (ulong i = start; i < end; i++)
        {
            if (s_mRAT[i] == (byte)PageType.Empty)
            {
                freePages++;
            }
        }

        return new RatZone
        {
            Start = start,
            End = end,
            SinglePageHint = start,
            RunHint = end,
            FreePages = freePages,
            FailedRun = ulong.MaxValue,
        };
    }

    /// <summary>
    /// Alloc a given number of pages, all of the same type. The pages follow each other in physical
    /// memory: a run never reaches over a hole.
    /// </summary>
    /// <param name="aType">A type of pages to alloc.</param>
    /// <param name="aPageCount">Number of pages to alloc. (default = 1)</param>
    /// <param name="zero">When true, the pages are cleared before they are returned.</param>
    /// <param name="aKeepFree">
    /// Pages that must stay free after the allocation; it fails otherwise.
    /// Checked under the lock, so callers that pass it never take the last
    /// <paramref name="aKeepFree"/> pages, while callers that pass 0 still can.
    /// </param>
    /// <param name="aBelow4GiB">When true, only pages below 4 GiB will do, for a device with 32-bit addresses.</param>
    /// <returns>A pointer to the first page on success, null on failure.</returns>
    public static void* AllocPages(PageType aType, ulong aPageCount = 1, bool zero = false, ulong aKeepFree = 0, bool aBelow4GiB = false)
    {
        byte* pageAddress;

        // The scan and the mark are one step under the lock: a preemption
        // between finding an empty run and claiming it would let another
        // thread claim the same pages.
        using (s_ratLock.AcquireCollectorLock())
        {
            // ZehOS patch user-frame-reserve, see PATCHES.md
            if (aKeepFree != 0 && (FreePageCount < aPageCount || FreePageCount - aPageCount < aKeepFree))
            {
                return null;
            }

            // ZehOS patch ram-regionen, see PATCHES.md
            byte* startPage = aBelow4GiB ? null : TakeRun(ref s_highZone, aPageCount);
            if (startPage == null)
            {
                startPage = TakeRun(ref s_lowZone, aPageCount);
            }

            if (startPage == null)
            {
                return null;
            }

            long offset = startPage - s_mRAT;
            s_mRAT[offset] = (byte)aType;

            for (ulong i = 1; i < aPageCount; i++)
            {
                s_mRAT[(ulong)offset + i] = (byte)PageType.Extension;
            }

            pageAddress = RamStart + (ulong)offset * PageSize;
        }

        // Cleared after the lock is released: the run is already marked as
        // ours, and clearing a large run with interrupts masked would hold
        // off every IRQ for as long as the clear takes.
        if (zero)
        {
            ulong* ptr = (ulong*)pageAddress;
            ulong count = (PageSize * aPageCount) / sizeof(ulong);
            for (ulong i = 0; i < count; i++)
            {
                ptr[i] = 0;
            }
        }

        return pageAddress;
    }

    /// <summary>
    /// Finds a run of empty pages in a zone, moves the zone's hints past it and counts its pages as
    /// used. The caller holds the lock and marks the run.
    /// </summary>
    /// <param name="zone">The zone to search.</param>
    /// <param name="aPageCount">The number of pages of the run.</param>
    /// <returns>The entry of the first page of the run, or <c>null</c> when the zone has none.</returns>
    private static byte* TakeRun(ref RatZone zone, ulong aPageCount)
    {
        // A request for no page fails too; noted as FailedRun it would block the whole zone.
        if (aPageCount == 0 || aPageCount > zone.FreePages || aPageCount >= zone.FailedRun)
        {
            return null;
        }

        // Alloc single pages and small runs at bottom, large runs at top to help reduce
        // fragmentation (ZehOS patch page-alloc-split, see PATCHES.md).
        // Each search starts where the last one of its kind ended, and scans the whole
        // zone before it fails: starting from the bottom (or the top) every time scanned
        // every page allocated so far, which made filling the memory take time in the
        // square of its size.
        byte* zoneStart = s_mRAT + zone.Start;
        byte* zoneEnd = s_mRAT + zone.End;
        byte* startPage;
        if (aPageCount == 1)
        {
            startPage = FindEmptyPage(s_mRAT + zone.SinglePageHint, zoneEnd);
            if (startPage == null && zone.SinglePageHint != zone.Start)
            {
                startPage = FindEmptyPage(zoneStart, zoneEnd);
            }
        }
        else if (aPageCount <= SmallRunPages)
        {
            // ZehOS patch page-alloc-split, see PATCHES.md
            // First fit from the lowest empty page: no page below the hint is empty,
            // so no run starts there either.
            startPage = FindEmptyRunUpwards(s_mRAT + zone.SinglePageHint, zoneEnd, aPageCount);
            if (startPage == null && zone.SinglePageHint != zone.Start)
            {
                startPage = FindEmptyRunUpwards(zoneStart, zoneEnd, aPageCount);
            }
        }
        else
        {
            startPage = FindEmptyRun(zoneStart, s_mRAT + zone.RunHint, aPageCount);
            if (startPage == null && zone.RunHint != zone.End)
            {
                startPage = FindEmptyRun(zoneStart, zoneEnd, aPageCount);
            }
        }

        if (startPage == null)
        {
            zone.FailedRun = aPageCount;
            return null;
        }

        zone.FreePages -= aPageCount;
        ulong offset = (ulong)(startPage - s_mRAT);
        if (aPageCount == 1)
        {
            zone.SinglePageHint = offset + 1;
        }
        else if (aPageCount <= SmallRunPages)
        {
            // ZehOS patch page-alloc-split, see PATCHES.md
            // A small run that starts at the lowest empty page leaves no empty page below its
            // end, so the next search may start there. Without this, a series of small runs
            // with no single page between them scanned every run taken before it again.
            if (offset == zone.SinglePageHint)
            {
                zone.SinglePageHint = offset + aPageCount;
            }
        }
        else
        {
            zone.RunHint = offset;
        }

        return startPage;
    }

    /// <summary>
    /// Scans the RAT upwards from <paramref name="from"/> for an empty page.
    /// </summary>
    /// <param name="from">The RAT entry to start at.</param>
    /// <param name="end">The RAT entry after the last one to look at.</param>
    /// <returns>The entry of the empty page, or <c>null</c> when there is none from there.</returns>
    private static byte* FindEmptyPage(byte* from, byte* end)
    {
        for (byte* ptr = from; ptr < end; ptr++)
        {
            if ((PageType)(*ptr) == PageType.Empty)
            {
                return ptr;
            }
        }

        return null;
    }

    /// <summary>
    /// Scans the RAT upwards from <paramref name="from"/> for the first run of empty pages.
    /// </summary>
    /// <param name="from">The RAT entry to start at.</param>
    /// <param name="end">The RAT entry after the last one to look at.</param>
    /// <param name="aPageCount">The number of pages of the run.</param>
    /// <returns>The entry of the first page of the run, or <c>null</c> when there is none from there.</returns>
    // ZehOS patch page-alloc-split, see PATCHES.md
    private static byte* FindEmptyRunUpwards(byte* from, byte* end, ulong aPageCount)
    {
        ulong xCount = 0;
        for (byte* ptr = from; ptr < end; ptr++)
        {
            if (*ptr == (byte)PageType.Empty)
            {
                if (++xCount == aPageCount)
                {
                    return ptr - (aPageCount - 1);
                }
            }
            else
            {
                xCount = 0;
            }
        }

        return null;
    }

    /// <summary>
    /// Scans the RAT downwards from below <paramref name="end"/> for a run of empty pages.
    /// </summary>
    /// <param name="start">The lowest RAT entry to look at.</param>
    /// <param name="end">The RAT entry above the first one to look at.</param>
    /// <param name="aPageCount">The number of pages of the run.</param>
    /// <returns>The entry of the first page of the run, or <c>null</c> when there is none below <paramref name="end"/>.</returns>
    private static byte* FindEmptyRun(byte* start, byte* end, ulong aPageCount)
    {
        ulong xCount = 0;

        // This loop will FAIL if s_mRAT is ever 0. This should be impossible though
        // so we don't bother to account for such a case. xPos would also have issues.
        for (byte* ptr = end - 1; ptr >= start; ptr--)
        {
            if (*ptr == (byte)PageType.Empty)
            {
                if (++xCount == aPageCount)
                {
                    return ptr;
                }
            }
            else
            {
                xCount = 0;
            }
        }

        return null;
    }

    /// <summary>
    /// Get the first PageAllocator address.
    /// </summary>
    /// <param name="aPtr">A pointer to the block.</param>
    /// <returns>The index in RAT to which this pointer belongs</returns>
    /// <exception cref="Exception">Thrown if page type is not found.</exception>
    public static uint GetFirstPageAllocatorIndex(void* aPtr)
    {
        ulong xPos = (ulong)((byte*)aPtr - RamStart) / PageSize;
        // See note about when s_mRAT = 0 in Alloc.
        for (byte* p = s_mRAT + xPos; p >= s_mRAT; p--)
        {
            if (*p != (byte)PageType.Extension)
            {
                return (uint)(p - s_mRAT);
            }
        }

        throw new Exception("Page type not found. Likely RAT is rotten.");
    }

    /// <summary>
    /// Get the pointer to the start of the page containing the pointer's address
    /// </summary>
    /// <param name="aPtr"></param>
    /// <returns></returns>
    public static byte* GetPagePtr(void* aPtr) => (byte*)aPtr - (ulong)((byte*)aPtr - RamStart) % PageSize;

    /// <summary>
    /// Get the page type pointed by a pointer to the RAT entry.
    /// </summary>
    /// <param name="aPtr">A pointer to the page to get the type of.</param>
    /// <returns>The type, or <see cref="PageType.Empty"/> for an address in no page of the heap.</returns>
    /// <exception cref="Exception">Thrown if page type is not found.</exception>
    public static PageType GetPageType(void* aPtr)
    {
        if (aPtr < RamStart || aPtr >= HeapEnd)
        {
            return PageType.Empty;
        }

        var type = (PageType)s_mRAT[GetFirstPageAllocatorIndex(aPtr)];
        return type == PageType.Hole ? PageType.Empty : type;
    }

    /// <summary>
    /// Gets the allocation an address falls in: the first page of the run <see cref="AllocPages"/>
    /// handed out, and the type the run was allocated with.
    /// </summary>
    /// <remarks>
    /// Reads the address's RAT entry, and the entries before it while they are
    /// <see cref="PageType.Extension"/>: the cost depends on the size of the run, not on how many
    /// runs there are. Takes no lock: the caller keeps the run from being freed meanwhile (the
    /// garbage collector runs with the world stopped).
    /// </remarks>
    /// <param name="aPtr">Any address.</param>
    /// <param name="aStart">The first page of the run, or <c>null</c> when the address is in none.</param>
    /// <returns>
    /// The type of the run, or <see cref="PageType.Empty"/> for an address outside the heap, in a
    /// hole or in a free page.
    /// </returns>
    public static PageType GetAllocation(void* aPtr, out byte* aStart)
    {
        aStart = null;
        if (aPtr < RamStart || aPtr >= HeapEnd)
        {
            return PageType.Empty;
        }

        byte* entry = s_mRAT + (ulong)((byte*)aPtr - RamStart) / PageSize;
        while (*entry == (byte)PageType.Extension && entry > s_mRAT)
        {
            entry--;
        }

        var type = (PageType)(*entry);
        if (type == PageType.Empty || type == PageType.Extension || type == PageType.Hole)
        {
            return PageType.Empty;
        }

        aStart = RamStart + (ulong)(entry - s_mRAT) * PageSize;
        return type;
    }

    /// <summary>
    /// Free page.
    /// </summary>
    /// <param name="aPageIdx">A index to the page to be freed.</param>
    public static void Free(uint aPageIdx)
    {
        // Same lock as AllocPages: a concurrent scan must not see a run
        // half-released, and the zone's FreePages is a read-modify-write.
        using (s_ratLock.AcquireCollectorLock())
        {
            byte* p = s_mRAT + aPageIdx;
            byte* ratEnd = s_mRAT + s_ratEntries;
            *p = (byte)PageType.Empty;

            // Bound checked before the read: a run that ends on the last page
            // must not read the byte past the RAT to look for more Extension entries.
            for (p++; p < ratEnd && *p == (byte)PageType.Extension; p++)
            {
                *p = (byte)PageType.Empty;
            }

            // The searches of AllocPages find the pages again
            ref RatZone zone = ref s_lowZone;
            if (aPageIdx >= s_highZone.Start)
            {
                zone = ref s_highZone;
            }

            ulong runEnd = (ulong)(p - s_mRAT);
            zone.FreePages += runEnd - aPageIdx;
            zone.FailedRun = ulong.MaxValue;
            if (aPageIdx < zone.SinglePageHint)
            {
                zone.SinglePageHint = aPageIdx;
            }

            if (runEnd > zone.RunHint)
            {
                zone.RunHint = runEnd;
            }
        }
    }

    /// <summary>
    /// Free the page this pointer points to
    /// </summary>
    /// <param name="aPtr">A pointer into the run to free.</param>
    /// <remarks>
    /// The head lookup runs outside the lock: it only walks entries of the
    /// caller's own run, which nothing else writes, and it can throw, which
    /// allocates and would re-enter <see cref="AllocPages"/> under the lock.
    /// </remarks>
    public static void Free(void* aPtr) => Free(GetFirstPageAllocatorIndex(aPtr));

    /// <summary>
    /// Alloc a given number of pages, all of the same type, as a
    /// <see cref="MemoryBlock"/>: how the layers above Core, which compile
    /// without unsafe code, take pages. <see cref="Free(MemoryBlock)"/> gives
    /// them back.
    /// </summary>
    /// <param name="aType">A type of pages to alloc.</param>
    /// <param name="aPageCount">Number of pages to alloc, at most the 4 GiB a block describes.</param>
    /// <param name="zero">When true, the pages are cleared before they are returned.</param>
    /// <param name="aBelow4GiB">When true, only pages below 4 GiB will do, for a device with 32-bit addresses.</param>
    /// <returns>The block over the pages on success, null on failure.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="aPageCount"/> spans more than a block describes.</exception>
    public static MemoryBlock? AllocBlock(PageType aType, ulong aPageCount, bool zero = false, bool aBelow4GiB = false)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(aPageCount, uint.MaxValue / PageSize);
        void* pages = AllocPages(aType, aPageCount, zero, aBelow4GiB: aBelow4GiB);
        return pages == null ? null : new MemoryBlock((ulong)pages, (uint)(aPageCount * PageSize));
    }

    /// <summary>
    /// Free the pages of a block <see cref="AllocBlock"/> returned.
    /// </summary>
    /// <param name="aBlock">The block.</param>
    public static void Free(MemoryBlock aBlock)
    {
        Free((void*)aBlock.Base);
    }

    /// <summary>
    /// Fills out per-PageType counts by scanning the RAT, holes left out. Returns zeros when
    /// the heap is not yet initialized. Used by the live-debug snapshot so
    /// the host VS Code extension can show RAT composition without pausing.
    /// </summary>
    public static void GetPageCountsByType(
        out ulong empty,
        out ulong gcHeap,
        out ulong heapSmall,
        out ulong heapMedium,
        out ulong heapLarge,
        out ulong unmanaged,
        out ulong pageDirectory,
        out ulong pageAllocator,
        out ulong smt,
        out ulong extension,
        out ulong unknown)
    {
        empty = gcHeap = heapSmall = heapMedium = heapLarge = unmanaged =
            pageDirectory = pageAllocator = smt = extension = unknown = 0;

        if (s_mRAT == null || TotalPageCount == 0)
        {
            return;
        }

        for (ulong i = 0; i < s_ratEntries; i++)
        {
            if (i == s_lowZone.End)
            {
                i = s_highZone.Start;
                if (i == s_ratEntries)
                {
                    break;
                }
            }

            byte b = s_mRAT[i];
            switch ((PageType)b)
            {
                case PageType.Empty: empty++; break;
                case PageType.GCHeap: gcHeap++; break;
                case PageType.HeapSmall: heapSmall++; break;
                case PageType.HeapMedium: heapMedium++; break;
                case PageType.HeapLarge: heapLarge++; break;
                case PageType.Unmanaged: unmanaged++; break;
                case PageType.PageDirectory: pageDirectory++; break;
                case PageType.PageAllocator: pageAllocator++; break;
                case PageType.SMT: smt++; break;
                case PageType.Extension: extension++; break;
                case PageType.Hole: break;
                default: unknown++; break;
            }
        }
    }

    internal static void DumpPageCounts()
    {
        GetPageCountsByType(
            out ulong empty,
            out ulong gcHeap,
            out ulong heapSmall,
            out ulong heapMedium,
            out ulong heapLarge,
            out ulong unmanaged,
            out ulong pageDirectory,
            out ulong pageAllocator,
            out ulong smt,
            out ulong extension,
            out ulong unknown);

        Serial.WriteString("[PageAllocator] Page counts by type:\n");
        Serial.WriteString("  Empty: "); Serial.WriteNumber(empty); Serial.WriteString("\n");
        Serial.WriteString("  GCHeap: "); Serial.WriteNumber(gcHeap); Serial.WriteString("\n");
        Serial.WriteString("  HeapSmall: "); Serial.WriteNumber(heapSmall); Serial.WriteString("\n");
        Serial.WriteString("  HeapMedium: "); Serial.WriteNumber(heapMedium); Serial.WriteString("\n");
        Serial.WriteString("  HeapLarge: "); Serial.WriteNumber(heapLarge); Serial.WriteString("\n");
        Serial.WriteString("  Unmanaged: "); Serial.WriteNumber(unmanaged); Serial.WriteString("\n");
        Serial.WriteString("  PageDirectory: "); Serial.WriteNumber(pageDirectory); Serial.WriteString("\n");
        Serial.WriteString("  PageAllocator: "); Serial.WriteNumber(pageAllocator); Serial.WriteString("\n");
        Serial.WriteString("  SMT: "); Serial.WriteNumber(smt); Serial.WriteString("\n");
        Serial.WriteString("  Extension: "); Serial.WriteNumber(extension); Serial.WriteString("\n");
        if (unknown > 0) { Serial.WriteString("  Unknown/Other: "); Serial.WriteNumber(unknown); Serial.WriteString("\n"); }
        Serial.WriteString("  Total: "); Serial.WriteNumber(TotalPageCount); Serial.WriteString("\n");
    }
}
