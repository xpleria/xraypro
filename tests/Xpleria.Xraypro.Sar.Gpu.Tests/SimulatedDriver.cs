using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core.Contexts;
using Silk.NET.Vulkan;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>
/// A Vulkan driver that computes nothing. It keeps account of what is created and released, and lets one chosen call fail.
/// It belongs to the test that made it and to the threads started from there, because Vulkan's functions have no room for
/// an object of ours.
/// </summary>
internal sealed unsafe class SimulatedDriver : IDisposable
{
    // On x64 and arm64 a function may be called with more arguments than it takes; Record makes use of that.
    private static readonly Dictionary<string, nint> Functions = new()
    {
        ["vkCreateInstance"] = (nint)(delegate* unmanaged<nint, nint, ulong*, Result>)&CreateInstance,
        ["vkDestroyInstance"] = (nint)(delegate* unmanaged<ulong, nint, void>)&DestroyParent,
        ["vkDestroyDevice"] = (nint)(delegate* unmanaged<ulong, nint, void>)&DestroyParent,
        ["vkEnumeratePhysicalDevices"] = (nint)(delegate* unmanaged<nint, uint*, nint*, Result>)&EnumeratePhysicalDevices,
        ["vkGetPhysicalDeviceProperties"] = (nint)(delegate* unmanaged<nint, PhysicalDeviceProperties*, void>)&GetProperties,
        ["vkGetPhysicalDeviceProperties2"] = (nint)(delegate* unmanaged<nint, PhysicalDeviceProperties2*, void>)&GetProperties2,
        ["vkGetPhysicalDeviceFeatures2"] = (nint)(delegate* unmanaged<nint, PhysicalDeviceFeatures2*, void>)&GetFeatures2,
        ["vkGetPhysicalDeviceMemoryProperties"] = (nint)(delegate* unmanaged<nint, PhysicalDeviceMemoryProperties*, void>)&GetMemory,
        ["vkGetPhysicalDeviceMemoryProperties2"] = (nint)(delegate* unmanaged<nint, PhysicalDeviceMemoryProperties2*, void>)&GetMemory2,
        ["vkGetPhysicalDeviceQueueFamilyProperties"] = (nint)(delegate* unmanaged<nint, uint*, QueueFamilyProperties*, void>)&GetFamilies,
        ["vkEnumerateDeviceExtensionProperties"] = (nint)(delegate* unmanaged<nint, nint, uint*, ExtensionProperties*, Result>)&GetExtensions,
        ["vkGetDeviceQueue"] = (nint)(delegate* unmanaged<nint, uint, uint, nint*, void>)&GetQueue,
        ["vkGetDeviceProcAddr"] = (nint)(delegate* unmanaged<nint, byte*, nint>)&GetDeviceProcAddr,
        ["vkCreateDevice"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateBuffer"] = (nint)(delegate* unmanaged<nint, BufferCreateInfo*, nint, ulong*, Result>)&CreateBuffer,
        ["vkCreateCommandPool"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateFence"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateQueryPool"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateDescriptorSetLayout"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreatePipelineLayout"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateShaderModule"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateDescriptorPool"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkCreateAccelerationStructureKHR"] = (nint)(delegate* unmanaged<nint, AccelerationStructureCreateInfoKHR*, nint, ulong*, Result>)&CreateTree,
        ["vkCreateComputePipelines"] = (nint)(delegate* unmanaged<nint, ulong, uint, nint, nint, ulong*, Result>)&CreatePipelines,
        ["vkAllocateMemory"] = (nint)(delegate* unmanaged<nint, MemoryAllocateInfo*, nint, ulong*, Result>)&AllocateMemory,
        ["vkDestroyBuffer"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyCommandPool"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyFence"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyQueryPool"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyDescriptorSetLayout"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyPipelineLayout"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyShaderModule"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyDescriptorPool"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyAccelerationStructureKHR"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkDestroyPipeline"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkFreeMemory"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
        ["vkGetBufferMemoryRequirements"] = (nint)(delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)&GetRequirements,
        ["vkBindBufferMemory"] = (nint)(delegate* unmanaged<nint, ulong, ulong, ulong, Result>)&BindMemory,
        ["vkMapMemory"] = (nint)(delegate* unmanaged<nint, ulong, ulong, ulong, uint, nint*, Result>)&MapMemory,
        ["vkGetBufferDeviceAddress"] = (nint)(delegate* unmanaged<nint, nint, ulong>)&GetAddress,
        ["vkGetAccelerationStructureDeviceAddressKHR"] = (nint)(delegate* unmanaged<nint, nint, ulong>)&GetAddress,
        ["vkAllocateCommandBuffers"] = (nint)(delegate* unmanaged<nint, nint, ulong*, Result>)&AllocateFromPool,
        ["vkAllocateDescriptorSets"] = (nint)(delegate* unmanaged<nint, nint, ulong*, Result>)&AllocateFromPool,
        ["vkUpdateDescriptorSets"] = (nint)(delegate* unmanaged<nint, uint, WriteDescriptorSet*, uint, nint, void>)&UpdateSets,
        ["vkBeginCommandBuffer"] = (nint)(delegate* unmanaged<nint, nint, Result>)&BeginCommands,
        ["vkEndCommandBuffer"] = (nint)(delegate* unmanaged<nint, Result>)&EndCommands,
        ["vkResetFences"] = (nint)(delegate* unmanaged<nint, uint, ulong*, Result>)&ResetFences,
        ["vkQueueSubmit"] = (nint)(delegate* unmanaged<nint, uint, SubmitInfo*, ulong, Result>)&Submit,
        ["vkWaitForFences"] = (nint)(delegate* unmanaged<nint, uint, ulong*, uint, ulong, Result>)&Wait,
        ["vkGetAccelerationStructureBuildSizesKHR"] = (nint)(delegate* unmanaged<nint, uint, AccelerationStructureBuildGeometryInfoKHR*, nint, AccelerationStructureBuildSizesInfoKHR*, void>)&GetSizes,
        ["vkGetQueryPoolResults"] = (nint)(delegate* unmanaged<nint, ulong, uint, uint, nuint, ulong*, ulong, uint, Result>)&GetTimes,
        ["vkCmdPipelineBarrier"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdCopyBuffer"] = (nint)(delegate* unmanaged<nint, ulong, ulong, uint, BufferCopy*, void>)&CopyBuffer,
        ["vkCmdBindPipeline"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdBindDescriptorSets"] = (nint)(delegate* unmanaged<nint, int, ulong, uint, uint, ulong*, void>)&BindSets,
        ["vkCmdPushConstants"] = (nint)(delegate* unmanaged<nint, ulong, uint, uint, uint, ulong*, void>)&PushValues,
        ["vkCmdDispatch"] = (nint)(delegate* unmanaged<nint, uint, uint, uint, void>)&Dispatch,
        ["vkCmdResetQueryPool"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdWriteTimestamp"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdBuildAccelerationStructuresKHR"] = (nint)(delegate* unmanaged<nint, uint, AccelerationStructureBuildGeometryInfoKHR*, nint, void>)&BuildTrees,
        ["vkCreateSemaphore"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&CreateSemaphore,
        ["vkDestroySemaphore"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
    };

    private static readonly AsyncLocal<SimulatedDriver?> Flowing = new();

    [ThreadStatic]
    private static SimulatedDriver? _ofThread;

    // Held by every function, because a card may be used by several threads. Not a Lock, because it is left and entered
    // again within a function.
    private readonly object _gate = new();
    private int _met;

    // Everything alive, with the memory that the processor sees.
    private readonly Dictionary<ulong, nint> _live = [];

    // Sizes of the buffers, and of the blocks of the card's own memory.
    private readonly Dictionary<ulong, ulong> _buffers = [];
    private readonly Dictionary<ulong, ulong> _blocks = [];

    // Fences and commands of the work that the card may not have finished.
    private readonly Dictionary<ulong, nint> _working = [];

    // What an object cannot do without: a buffer its memory, a tree its buffer and the trees in it, a set its buffers.
    private readonly Dictionary<ulong, HashSet<ulong>> _needs = [];

    // Objects for which it is known what uses them, what the commands being recorded or complete use, and what the work
    // behind each fence uses.
    private readonly HashSet<ulong> _tracked = [];
    private readonly Dictionary<nint, HashSet<ulong>> _uses = [];
    private readonly Dictionary<ulong, HashSet<ulong>> _inUse = [];

    // Semaphores that have been raised.
    private readonly HashSet<ulong> _raised = [];

    // Fences that have been raised and not reset, commands that are being recorded, and commands that are complete and
    // not handed over.
    private readonly HashSet<ulong> _signalled = [];
    private readonly HashSet<nint> _recording = [];
    private readonly HashSet<nint> _complete = [];
    private ulong _last = 0x1000;
    private ulong _instance;

    public SimulatedDriver() => Flowing.Value = _ofThread = this;

    /// <summary>Starts a thread of the card that knows this driver. The library itself passes no context on.</summary>
    public void StartThread(Thread thread)
    {
        Flowing.Value = this;
        long start = Stopwatch.GetTimestamp();
        thread.Start();
        SlowestStart = Math.Max(SlowestStart, Stopwatch.GetElapsedTime(start).TotalSeconds);
    }

    /// <summary>Seconds that the system needed for the slowest thread.</summary>
    public double SlowestStart { get; private set; }

    private static SimulatedDriver Current => Flowing.Value ?? _ofThread!;

    /// <summary>The number of the call that does not come back, counted from 1 over all calls; 0 for none.</summary>
    public int HangAt { get; set; }

    /// <summary>Set when that call has begun, and when it has come back after all.</summary>
    public ManualResetEventSlim Hangs { get; } = new();

    public ManualResetEventSlim HasReturned { get; } = new();

    /// <summary>Lets that call come back.</summary>
    public ManualResetEventSlim GoOn { get; } = new();

    /// <summary>All calls so far.</summary>
    public int Met => Volatile.Read(ref _met);

    /// <summary>The cards of the machine.</summary>
    public List<(string Name, PhysicalDeviceType Type, bool HasRayQueries)> Cards { get; } =
        [("simulated", PhysicalDeviceType.DiscreteGpu, true)];

    /// <summary>The number of the call that fails, counted from 1 over all that can; 0 for none.</summary>
    public int FailAt { get; set; }

    /// <summary>What the failing call returns.</summary>
    public Result FailWith { get; set; } = Result.ErrorOutOfDeviceMemory;

    /// <summary>Calls so far that could have failed.</summary>
    public int Calls { get; private set; }

    /// <summary>Called whenever the card is waited for; its result is the answer.</summary>
    public Func<Result> WhenWaiting { get; set; } = () => Result.Success;

    public int Live => _live.Count;

    public List<string> Faults { get; } = [];

    /// <summary>For each piece of work its queue, the semaphore that it waits for and the one that it raises; 0 for none.</summary>
    public List<(nint Queue, ulong After, ulong Builds)> Work { get; } = [];

    /// <summary>Whether a wait counts as a call that can fail.</summary>
    public bool WaitsCanFail { get; set; } = true;

    /// <summary>Called whenever work is handed over; its result is the answer.</summary>
    public Func<Result> WhenSubmitting { get; set; } = () => Result.Success;

    /// <summary>What the limits of the driver say about the number of blocks of memory.</summary>
    public uint MostBlocks { get; set; } = 4096;

    /// <summary>Memory of the card that is taken now, and the most that ever was.</summary>
    public ulong Taken { get; private set; }

    public ulong MostTaken { get; set; }

    /// <summary>What the driver says the process can use, and what others in it use; null if it cannot say so.</summary>
    public (ulong Budget, ulong Others)? Budget { get; set; } = (1UL << 32, 0);

    /// <summary>The size of the card's heap, and of the one that the processor sees.</summary>
    public ulong HeapBytes { get; set; } = 1UL << 33;

    /// <summary>What each buffer needs beyond its own size.</summary>
    public ulong MorePerBuffer { get; set; }

    /// <summary>Whether the card has a second, small heap, and names its memory first.</summary>
    public bool HasSmallHeap { get; set; }

    /// <summary>The largest block of memory that the driver gives.</summary>
    public ulong GreatestBlock { get; set; } = 1UL << 32;

    // Only if the driver computes: what the commands do, the buffers of each set, and what was bound and handed to the shader.
    private readonly Dictionary<nint, List<(bool Traces, Action<double> Do)>> _steps = [];
    private readonly Dictionary<(ulong Set, uint Binding), ulong> _bindings = [];
    private readonly Dictionary<nint, ulong> _bound = [];
    private readonly Dictionary<nint, ulong[]> _pushed = [];
    private readonly List<Action> _late = [];

    /// <summary>
    /// Whether copies are made and batches answered. Every ray then hits a triangle with its own number, at its greatest distance.
    /// </summary>
    public bool Computes { get; init; }

    /// <summary>
    /// Which part of a step is done, from 0 to 1; the driver reports success in any case. Asked with whether the commands trace,
    /// and the number of the step within them. A batch copies its rays, traces, copies the hits, and may copy the rays back.
    /// </summary>
    public Func<bool, int, double> Does { get; set; } = (_, _) => 1;

    /// <summary>Whether what is left out is done in <see cref="CatchUp"/>.</summary>
    public bool IsLate { get; set; }

    /// <summary>Does what was left out so far.</summary>
    public void CatchUp()
    {
        lock (_gate)
        {
            _late.ForEach(step => step());
            _late.Clear();
        }
    }

    private nint Host(ulong buffer) => _live[_needs[buffer].Single()];

    private void Compute(nint commands)
    {
        List<(bool Traces, Action<double> Do)> steps = _steps[commands];
        bool traces = steps.Any(step => step.Traces);
        for (int i = 0; i < steps.Count; i++)
        {
            double part = Does(traces, i);
            Action<double> step = steps[i].Do;
            step(part);
            if (IsLate && part < 1)
            {
                _late.Add(() => step(1));
            }
        }
    }

    // As the shader does.
    private static void Trace(uint* rays, uint* hits, ulong[] values, double part)
    {
        (uint count, uint number) = ((uint)values[1], (uint)(values[2] >> 32));
        for (uint i = 0; i < (uint)Math.Round(count * part); i++)
        {
            (hits[4 * i], hits[(4 * i) + 1], hits[(4 * i) + 2], hits[(4 * i) + 3]) = (rays[(8 * i) + 7], i, 0, 0);
            if (number != 0 && i % 64 == 0)
            {
                uint* proof = hits + (4 * (count + (i / 64)));
                (proof[0], proof[1], proof[2], proof[3]) = (number, rays[8 * count], rays[(8 * count) + 7], i / 64);
            }
        }
    }

    /// <summary>A wait for the card that may take longer is a fault.</summary>
    public TimeSpan LongestWait { get; init; } = TimeSpan.FromSeconds(10);

    public Vk Load() => new(new LamdaNativeContext(name => Functions.GetValueOrDefault(name)));

    public void Dispose()
    {
        foreach (nint memory in _live.Values)
        {
            NativeMemory.Free((void*)memory);
        }

        _live.Clear();
        Flowing.Value = _ofThread = null;
    }

    // Holds the driver until the end of a function.
    private readonly ref struct Inside(SimulatedDriver driver)
    {
        public void Dispose() => Monitor.Exit(driver._gate);
    }

    // Lets others in while a test decides about the answer, which may take long.
    private Result Ask(Func<Result> test)
    {
        Monitor.Exit(_gate);
        try
        {
            return test();
        }
        finally
        {
            Monitor.Enter(_gate);
        }
    }

    // The first thing that every function does.
    private static Inside Meet()
    {
        SimulatedDriver driver = Current;
        bool hangs;
        lock (driver._gate)
        {
            hangs = ++driver._met == driver.HangAt;
        }

        if (hangs)
        {
            driver.Hangs.Set();
            driver.GoOn.Wait();
            driver.HasReturned.Set();
        }

        Monitor.Enter(driver._gate);
        return new Inside(driver);
    }

    private Result Step()
    {
        Calls++;
        return Calls == FailAt ? FailWith : Result.Success;
    }

    private Result Make(ulong* made, nint memory = 0)
    {
        Result result = Step();
        if (result == Result.Success)
        {
            *made = ++_last;
            _live.Add(_last, memory);
        }

        return result;
    }

    private void Need(ulong handle, ulong needed)
    {
        if (!_needs.TryGetValue(handle, out HashSet<ulong>? all))
        {
            _needs.Add(handle, all = []);
        }

        all.Add(needed);
    }

    private void Use(nint commands, ulong handle)
    {
        if (!_live.ContainsKey(handle) && !_needs.ContainsKey(handle))
        {
            Faults.Add($"{handle:X} used after its release");
        }

        _uses[commands].Add(handle);
    }

    // With everything that is needed in between.
    private HashSet<ulong> All(IEnumerable<ulong> handles)
    {
        var all = new HashSet<ulong>();
        var open = new Stack<ulong>(handles);
        while (open.TryPop(out ulong handle))
        {
            if (all.Add(handle) && _needs.TryGetValue(handle, out HashSet<ulong>? needed))
            {
                foreach (ulong one in needed)
                {
                    open.Push(one);
                }
            }
        }

        return all;
    }

    // Every buffer and every tree has addresses of its own, from which it can be told. The driver promises no more than a
    // multiple of 4, so whoever needs a multiple of 16 or 128 has to see to it.
    private const int AddressShift = 32;
    private const ulong AddressOffset = 0x10044;

    private static ulong At(ulong address) => address >> AddressShift;

    private void Release(ulong handle, int mayRemain)
    {
        // Of what is not tracked, such as a pool or a pipeline, any work may make use.
        if (_tracked.Contains(handle) ? _inUse.Values.Any(used => used.Contains(handle)) : _working.Count > 0)
        {
            Faults.Add($"{handle:X} released while the card may still use it");
        }

        if (!_live.Remove(handle, out nint memory))
        {
            Faults.Add($"{handle:X} released twice or never made");
        }

        NativeMemory.Free((void*)memory);
        _buffers.Remove(handle);
        _tracked.Remove(handle);
        _needs.Remove(handle);
        if (_blocks.Remove(handle, out ulong size))
        {
            Taken -= size;
        }

        if (_live.Count > mayRemain)
        {
            Faults.Add($"{_live.Count} objects alive after the release of what they belong to");
        }
    }

    [UnmanagedCallersOnly]
    private static Result CreateInstance(nint info, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        Result result = Current.Make(made);
        Current._instance = *made;
        return result;
    }

    // The instance goes last, the device last but one.
    [UnmanagedCallersOnly]
    private static void DestroyParent(ulong handle, nint allocator)
    {
        using Inside inside = Meet();
        Current.Release(handle, handle == Current._instance ? 0 : 1);
    }

    [UnmanagedCallersOnly]
    private static Result EnumeratePhysicalDevices(nint instance, uint* count, nint* devices)
    {
        using Inside inside = Meet();
        Result result = Current.Step();
        *count = (uint)Current.Cards.Count;
        for (int i = 0; devices != null && i < *count; i++)
        {
            devices[i] = i + 1;
        }

        return result;
    }

    private static void Fill(nint device, ref PhysicalDeviceProperties properties)
    {
        (string name, PhysicalDeviceType type, _) = Current.Cards[(int)device - 1];
        properties.ApiVersion = Vk.Version12;
        properties.DeviceType = type;
        properties.Limits.TimestampPeriod = 1;
        properties.Limits.MaxMemoryAllocationCount = Current.MostBlocks;
        fixed (byte* text = properties.DeviceName)
        {
            Encoding.UTF8.GetBytes(name + "\0", new Span<byte>(text, 256));
        }
    }

    [UnmanagedCallersOnly]
    private static void GetProperties(nint device, PhysicalDeviceProperties* properties)
    {
        using Inside inside = Meet();
        Fill(device, ref *properties);
    }

    [UnmanagedCallersOnly]
    private static void GetProperties2(nint device, PhysicalDeviceProperties2* properties)
    {
        using Inside inside = Meet();
        Fill(device, ref properties->Properties);
        for (var next = (BaseOutStructure*)properties->PNext; next != null; next = next->PNext)
        {
            if (next->SType == StructureType.PhysicalDeviceVulkan11Properties)
            {
                ((PhysicalDeviceVulkan11Properties*)next)->MaxMemoryAllocationSize = Current.GreatestBlock;
            }
            else if (next->SType == StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr)
            {
                var trees = (PhysicalDeviceAccelerationStructurePropertiesKHR*)next;
                (trees->MaxPrimitiveCount, trees->MinAccelerationStructureScratchOffsetAlignment) = ((1 << 21) - 1, 128);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void GetFeatures2(nint device, PhysicalDeviceFeatures2* features)
    {
        using Inside inside = Meet();
        for (var next = (BaseOutStructure*)features->PNext; next != null; next = next->PNext)
        {
            if (next->SType == StructureType.PhysicalDeviceVulkan12Features)
            {
                var twelve = (PhysicalDeviceVulkan12Features*)next;
                twelve->BufferDeviceAddress = twelve->TimelineSemaphore = true;
            }
            else if (next->SType == StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr)
            {
                ((PhysicalDeviceAccelerationStructureFeaturesKHR*)next)->AccelerationStructure = true;
            }
            else if (next->SType == StructureType.PhysicalDeviceRayQueryFeaturesKhr)
            {
                ((PhysicalDeviceRayQueryFeaturesKHR*)next)->RayQuery = Current.Cards[(int)device - 1].HasRayQueries;
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void GetMemory(nint device, PhysicalDeviceMemoryProperties* memory)
    {
        using Inside inside = Meet();
        Fill(memory);
    }

    [UnmanagedCallersOnly]
    private static void GetMemory2(nint device, PhysicalDeviceMemoryProperties2* memory)
    {
        using Inside inside = Meet();
        Fill(&memory->MemoryProperties);
        var budget = (PhysicalDeviceMemoryBudgetPropertiesEXT*)memory->PNext;
        if (Current.Budget is not var (usable, others) || budget->SType != StructureType.PhysicalDeviceMemoryBudgetPropertiesExt)
        {
            Current.Faults.Add("asked for a budget that the driver does not know");
            return;
        }

        budget->HeapBudget[0] = usable;
        budget->HeapUsage[0] = Current.Taken + others;
    }

    private static void Fill(PhysicalDeviceMemoryProperties* memory)
    {
        const MemoryPropertyFlags Host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        memory->MemoryHeapCount = 2;
        memory->MemoryHeaps[0] = new MemoryHeap { Size = Current.HeapBytes, Flags = MemoryHeapFlags.DeviceLocalBit };
        memory->MemoryHeaps[1].Size = Current.HeapBytes;
        memory->MemoryTypeCount = 3;
        memory->MemoryTypes[0].PropertyFlags = MemoryPropertyFlags.DeviceLocalBit;
        memory->MemoryTypes[1] = new MemoryType { PropertyFlags = Host, HeapIndex = 1 };
        memory->MemoryTypes[2] = new MemoryType { PropertyFlags = Host | MemoryPropertyFlags.HostCachedBit, HeapIndex = 1 };
        if (Current.HasSmallHeap)
        {
            memory->MemoryHeapCount = 3;
            memory->MemoryHeaps[2] = new MemoryHeap { Size = 256 << 20, Flags = MemoryHeapFlags.DeviceLocalBit };
            memory->MemoryTypeCount = 4;
            memory->MemoryTypes[3] = memory->MemoryTypes[0];
            memory->MemoryTypes[0].HeapIndex = 2;
        }
    }

    [UnmanagedCallersOnly]
    private static void GetFamilies(nint device, uint* count, QueueFamilyProperties* families)
    {
        using Inside inside = Meet();
        *count = 1;
        if (families != null)
        {
            *families = new QueueFamilyProperties
            {
                QueueFlags = QueueFlags.ComputeBit | QueueFlags.TransferBit, QueueCount = 2, TimestampValidBits = 64,
            };
        }
    }

    [UnmanagedCallersOnly]
    private static Result GetExtensions(nint device, nint layer, uint* count, ExtensionProperties* extensions)
    {
        using Inside inside = Meet();
        string[] names = ["VK_KHR_acceleration_structure", "VK_KHR_ray_query", "VK_KHR_deferred_host_operations", "VK_EXT_memory_budget"];
        names = Current.Budget is null ? names[..^1] : names;
        *count = (uint)names.Length;
        for (int i = 0; extensions != null && i < names.Length; i++)
        {
            Encoding.UTF8.GetBytes(names[i] + "\0", new Span<byte>(extensions[i].ExtensionName, 256));
        }

        return Result.Success;
    }

    [UnmanagedCallersOnly]
    private static void GetQueue(nint device, uint family, uint index, nint* queue)
    {
        using Inside inside = Meet();
        *queue = (nint)index + 1;
    }

    [UnmanagedCallersOnly]
    private static nint GetDeviceProcAddr(nint device, byte* name)
    {
        using Inside inside = Meet();
        return Functions.GetValueOrDefault(Marshal.PtrToStringUTF8((nint)name)!);
    }

    [UnmanagedCallersOnly]
    private static Result Create(nint parent, nint info, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        return Current.Make(made);
    }

    [UnmanagedCallersOnly]
    private static Result CreateBuffer(nint device, BufferCreateInfo* info, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        Result result = Current.Make(made);
        if (result == Result.Success)
        {
            Current._buffers.Add(*made, info->Size);
            Current._tracked.Add(*made);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result CreateTree(nint device, AccelerationStructureCreateInfoKHR* info, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        Result result = Current.Make(made);
        if (result == Result.Success)
        {
            Current._tracked.Add(*made);
            Current.Need(*made, info->Buffer.Handle);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result CreateSemaphore(nint device, nint info, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        Result result = Current.Make(made);
        if (result == Result.Success)
        {
            Current._tracked.Add(*made);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result CreatePipelines(nint device, ulong cache, uint count, nint infos, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        return Current.Make(made);
    }

    [UnmanagedCallersOnly]
    private static Result AllocateMemory(nint device, MemoryAllocateInfo* info, nint allocator, ulong* made)
    {
        using Inside inside = Meet();
        // Memory of the card is only accounted for; what the processor sees is real.
        nint memory = info->MemoryTypeIndex is 0 or 3 && !Current.Computes ? 0 : (nint)NativeMemory.Alloc((nuint)info->AllocationSize);
        if (memory != 0 && info->MemoryTypeIndex is 0 or 3)
        {
            // Freed memory can still hold the same scene, and then a copy that is left out would not show.
            NativeMemory.Fill((void*)memory, (nuint)info->AllocationSize, 0xCD);
        }

        Result result = Current.Make(made, memory);
        if (result != Result.Success)
        {
            NativeMemory.Free((void*)memory);
            return result;
        }

        Current._tracked.Add(*made);
        if (info->MemoryTypeIndex == (Current.HasSmallHeap ? 3 : 0))
        {
            Current._blocks.Add(*made, info->AllocationSize);
            Current.Taken += info->AllocationSize;
            Current.MostTaken = Math.Max(Current.MostTaken, Current.Taken);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static void Destroy(nint device, ulong handle, nint allocator)
    {
        using Inside inside = Meet();
        Current.Release(handle, int.MaxValue);
    }

    [UnmanagedCallersOnly]
    private static void GetRequirements(nint device, ulong buffer, MemoryRequirements* requirements)
    {
        using Inside inside = Meet();
        *requirements = new MemoryRequirements
        {
            Size = (Current._buffers[buffer] + Current.MorePerBuffer + 0xFFFF) & ~0xFFFFUL, Alignment = 16, MemoryTypeBits = 15,
        };
    }

    [UnmanagedCallersOnly]
    private static Result BindMemory(nint device, ulong buffer, ulong memory, ulong offset)
    {
        using Inside inside = Meet();
        Current.Need(buffer, memory);
        return Current.Step();
    }

    [UnmanagedCallersOnly]
    private static Result MapMemory(nint device, ulong memory, ulong offset, ulong size, uint flags, nint* host)
    {
        using Inside inside = Meet();
        *host = Current._live[memory];
        return Current.Step();
    }

    [UnmanagedCallersOnly]
    private static ulong GetAddress(nint device, nint info)
    {
        using Inside inside = Meet();
        // The handle comes after the type and the pointer to more, for a buffer and for a tree.
        return (((ulong*)info)[2] << AddressShift) + AddressOffset;
    }

    // These go with their pool.
    [UnmanagedCallersOnly]
    private static Result AllocateFromPool(nint device, nint info, ulong* made)
    {
        using Inside inside = Meet();
        *made = ++Current._last;
        return Current.Step();
    }

    [UnmanagedCallersOnly]
    private static void UpdateSets(nint device, uint writeCount, WriteDescriptorSet* writes, uint copyCount, nint copies)
    {
        using Inside inside = Meet();
        for (uint i = 0; i < writeCount; i++)
        {
            Current.Need(writes[i].DstSet.Handle, writes[i].PBufferInfo->Buffer.Handle);
            Current._bindings[(writes[i].DstSet.Handle, writes[i].DstBinding)] = writes[i].PBufferInfo->Buffer.Handle;
        }
    }

    [UnmanagedCallersOnly]
    private static Result BeginCommands(nint commands, nint info)
    {
        using Inside inside = Meet();
        if (Current._working.ContainsValue(commands))
        {
            Current.Faults.Add("commands recorded again while the card may still work on them");
        }

        Current._complete.Remove(commands);
        Current._recording.Remove(commands);
        Result result = Current.Step();
        if (result == Result.Success)
        {
            Current._recording.Add(commands);
            Current._uses[commands] = [];
            Current._steps[commands] = [];
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result EndCommands(nint commands)
    {
        using Inside inside = Meet();
        if (!Current._recording.Remove(commands))
        {
            Current.Faults.Add("commands ended that were not begun");
        }

        Result result = Current.Step();
        if (result == Result.Success)
        {
            Current._complete.Add(commands);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result ResetFences(nint device, uint count, ulong* fence)
    {
        using Inside inside = Meet();
        if (Current._working.ContainsKey(*fence))
        {
            Current.Faults.Add("fence reset while the card may still raise it");
        }

        Result result = Current.Step();
        if (result == Result.Success)
        {
            Current._signalled.Remove(*fence);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result Submit(nint queue, uint count, SubmitInfo* submit, ulong fence)
    {
        using Inside inside = Meet();
        Result result = Current.Step();
        if (result == Result.Success)
        {
            result = Current.Ask(Current.WhenSubmitting);
        }

        // A loss leaves open whether the card has begun.
        if (result is Result.Success or Result.ErrorDeviceLost)
        {
            var trees = (TimelineSemaphoreSubmitInfo*)submit->PNext;
            ulong after = submit->WaitSemaphoreCount == 0 ? 0 : submit->PWaitSemaphores->Handle;
            ulong builds = submit->SignalSemaphoreCount == 0 ? 0 : submit->PSignalSemaphores->Handle;
            Current.Work.Add((queue, after, builds));
            if (Current._signalled.Contains(fence) || !Current._complete.Remove(submit->PCommandBuffers->Handle))
            {
                Current.Faults.Add("handed over with a fence that is still raised, or with incomplete commands");
            }

            if ((after != 0 && !Current._live.ContainsKey(after)) || (builds != 0 && !Current._live.ContainsKey(builds)))
            {
                Current.Faults.Add("uses a semaphore that has been released");
            }

            if (after != 0 && (!Current._raised.Contains(after) || *trees->PWaitSemaphoreValues != 1
                || *submit->PWaitDstStageMask != PipelineStageFlags.ComputeShaderBit))
            {
                Current.Faults.Add("waits for a tree that nobody builds, or in the wrong stage");
            }

            if (builds != 0 && (!Current._raised.Add(builds) || *trees->PSignalSemaphoreValues != 1))
            {
                Current.Faults.Add("a semaphore is raised twice or to the wrong value");
            }

            nint commands = submit->PCommandBuffers->Handle;
            Current._working.Add(fence, commands);
            Current._inUse.Add(fence, Current.All([.. Current._uses[commands], after, builds]));
            if (Current._uses[commands].Count == 0 || Current._uses[commands].Any(used => !Current._live.ContainsKey(used) && !Current._needs.ContainsKey(used)))
            {
                Current.Faults.Add("handed over with nothing to work on, or with something that has been released");
            }

            Current.Compute(commands);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static void BuildTrees(nint commands, uint count, AccelerationStructureBuildGeometryInfoKHR* tree, nint ranges)
    {
        using Inside inside = Meet();
        if (tree->ScratchData.DeviceAddress % 128 != 0
            || (tree->Type == AccelerationStructureTypeKHR.TopLevelKhr && tree->PGeometries->Geometry.Instances.Data.DeviceAddress % 16 != 0))
        {
            Current.Faults.Add("the tree is built from or in memory at the wrong place");
        }

        ulong made = tree->DstAccelerationStructure.Handle;
        Current.Use(commands, made);
        Current.Use(commands, At(tree->ScratchData.DeviceAddress));
        for (uint i = 0; i < tree->GeometryCount; i++)
        {
            AccelerationStructureGeometryDataKHR* part = &tree->PGeometries[i].Geometry;
            if (tree->Type == AccelerationStructureTypeKHR.BottomLevelKhr)
            {
                Current.Use(commands, At(part->Triangles.VertexData.DeviceAddress));
                Current.Use(commands, At(part->Triangles.IndexData.DeviceAddress));
                continue;
            }

            // The upper tree names the lower one in memory that the processor has written.
            ulong address = part->Instances.Data.DeviceAddress, buffer = At(address);
            Current.Use(commands, buffer);
            nint host = Current._needs[buffer].Select(memory => Current._live[memory]).Single();
            var instance = Unsafe.ReadUnaligned<AccelerationStructureInstanceKHR>(
                (void*)(host + (nint)(address - (buffer << AddressShift) - AddressOffset)));
            Current.Use(commands, At(instance.AccelerationStructureReference));
            Current.Need(made, At(instance.AccelerationStructureReference));
        }
    }

    [UnmanagedCallersOnly]
    private static Result Wait(nint device, uint count, ulong* fence, uint all, ulong nanoseconds)
    {
        using Inside inside = Meet();
        if (nanoseconds > Current.LongestWait.TotalNanoseconds)
        {
            Current.Faults.Add("waits for longer than the time limit");
        }

        Result result = Current.WaitsCanFail ? Current.Step() : Result.Success;
        if (result == Result.Success)
        {
            result = Current.Ask(Current.WhenWaiting);
        }

        if (result is Result.Success or Result.ErrorDeviceLost)
        {
            Current._working.Remove(*fence);
            Current._inUse.Remove(*fence);
            Current._signalled.Add(*fence);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static void GetSizes(
        nint device, uint type, AccelerationStructureBuildGeometryInfoKHR* info, nint counts, AccelerationStructureBuildSizesInfoKHR* sizes)
    {
        using Inside inside = Meet();
        sizes->AccelerationStructureSize = 1000;
        sizes->BuildScratchSize = 1000;
    }

    [UnmanagedCallersOnly]
    private static Result GetTimes(
        nint device, ulong pool, uint first, uint count, nuint size, ulong* times, ulong stride, uint flags)
    {
        using Inside inside = Meet();
        (times[0], times[1]) = (100, 200);
        return Current.Step();
    }

    [UnmanagedCallersOnly]
    private static void CopyBuffer(nint commands, ulong from, ulong to, uint count, BufferCopy* regions)
    {
        using Inside inside = Meet();
        Current.Use(commands, from);
        Current.Use(commands, to);
        if (Current.Computes)
        {
            byte* source = (byte*)Current.Host(from) + regions->SrcOffset, target = (byte*)Current.Host(to) + regions->DstOffset;
            ulong bytes = regions->Size;
            Current._steps[commands].Add((false, part =>
                System.Buffer.MemoryCopy(source, target, bytes, (ulong)(bytes / 4 * part) * 4)));
        }
    }

    [UnmanagedCallersOnly]
    private static void BindSets(nint commands, int point, ulong layout, uint first, uint count, ulong* sets)
    {
        using Inside inside = Meet();
        for (uint i = 0; i < count; i++)
        {
            Current.Use(commands, sets[i]);
            Current._bound[commands] = sets[i];
        }
    }

    // The first value of the shader is the address of the tree.
    [UnmanagedCallersOnly]
    private static void PushValues(nint commands, ulong layout, uint stages, uint offset, uint size, ulong* values)
    {
        using Inside inside = Meet();
        Current.Use(commands, At(*values));
        Current._pushed[commands] = new Span<ulong>(values, (int)size / sizeof(ulong)).ToArray();
    }

    [UnmanagedCallersOnly]
    private static void Dispatch(nint commands, uint x, uint y, uint z)
    {
        using Inside inside = Meet();
        ulong[] values = Current._pushed[commands];
        if (x != ((uint)values[1] + 63) / 64 || y != 1 || z != 1)
        {
            Current.Faults.Add("another number of groups than the rays need");
        }

        if (Current.Computes)
        {
            ulong set = Current._bound[commands];
            uint* rays = (uint*)Current.Host(Current._bindings[(set, 0)]), hits = (uint*)Current.Host(Current._bindings[(set, 1)]);
            Current._steps[commands].Add((true, part => Trace(rays, hits, values, part)));
        }
    }

    [UnmanagedCallersOnly]
    private static void Record()
    {
        using Inside inside = Meet();
    }
}
