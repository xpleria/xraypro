using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core.Contexts;
using Silk.NET.Vulkan;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>
/// A Vulkan driver that computes nothing. It keeps account of what is created and released, and lets one chosen call fail.
/// It belongs to the thread that made it, because Vulkan's functions have no room for an object of ours.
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
        ["vkCreateAccelerationStructureKHR"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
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
        ["vkUpdateDescriptorSets"] = (nint)(delegate* unmanaged<nint, uint, nint, uint, nint, void>)&UpdateSets,
        ["vkBeginCommandBuffer"] = (nint)(delegate* unmanaged<nint, nint, Result>)&BeginCommands,
        ["vkEndCommandBuffer"] = (nint)(delegate* unmanaged<nint, Result>)&EndCommands,
        ["vkResetFences"] = (nint)(delegate* unmanaged<nint, uint, ulong*, Result>)&ResetFences,
        ["vkQueueSubmit"] = (nint)(delegate* unmanaged<nint, uint, SubmitInfo*, ulong, Result>)&Submit,
        ["vkWaitForFences"] = (nint)(delegate* unmanaged<nint, uint, ulong*, uint, ulong, Result>)&Wait,
        ["vkGetAccelerationStructureBuildSizesKHR"] = (nint)(delegate* unmanaged<nint, uint, AccelerationStructureBuildGeometryInfoKHR*, nint, AccelerationStructureBuildSizesInfoKHR*, void>)&GetSizes,
        ["vkGetQueryPoolResults"] = (nint)(delegate* unmanaged<nint, ulong, uint, uint, nuint, ulong*, ulong, uint, Result>)&GetTimes,
        ["vkCmdPipelineBarrier"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdCopyBuffer"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdBindPipeline"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdBindDescriptorSets"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdPushConstants"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdDispatch"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdResetQueryPool"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdWriteTimestamp"] = (nint)(delegate* unmanaged<void>)&Record,
        ["vkCmdBuildAccelerationStructuresKHR"] = (nint)(delegate* unmanaged<nint, uint, AccelerationStructureBuildGeometryInfoKHR*, nint, void>)&BuildTrees,
        ["vkCreateSemaphore"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong*, Result>)&Create,
        ["vkDestroySemaphore"] = (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Destroy,
    };

    [ThreadStatic]
    private static SimulatedDriver? _current;

    // Everything alive, with the memory that the processor sees.
    private readonly Dictionary<ulong, nint> _live = [];

    // Sizes of the buffers, and of the blocks of the card's own memory.
    private readonly Dictionary<ulong, ulong> _buffers = [];
    private readonly Dictionary<ulong, ulong> _blocks = [];

    // Fences and commands of the work that the card may not have finished.
    private readonly Dictionary<ulong, nint> _working = [];

    // Semaphores that have been raised.
    private readonly HashSet<ulong> _raised = [];

    // Fences that have been raised and not reset, commands that are being recorded, and commands that are complete and
    // not handed over.
    private readonly HashSet<ulong> _signalled = [];
    private readonly HashSet<nint> _recording = [];
    private readonly HashSet<nint> _complete = [];
    private ulong _last = 0x1000;
    private ulong _instance;

    public SimulatedDriver() => _current = this;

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

    public Vk Load() => new(new LamdaNativeContext(name => Functions.GetValueOrDefault(name)));

    public void Dispose()
    {
        foreach (nint memory in _live.Values)
        {
            NativeMemory.Free((void*)memory);
        }

        _live.Clear();
        _current = null;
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

    private void Release(ulong handle, int mayRemain)
    {
        if (_working.Count > 0)
        {
            Faults.Add($"{handle:X} released while the card may still use it");
        }

        if (!_live.Remove(handle, out nint memory))
        {
            Faults.Add($"{handle:X} released twice or never made");
        }

        NativeMemory.Free((void*)memory);
        _buffers.Remove(handle);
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
        Result result = _current!.Make(made);
        _current._instance = *made;
        return result;
    }

    // The instance goes last, the device last but one.
    [UnmanagedCallersOnly]
    private static void DestroyParent(ulong handle, nint allocator) =>
        _current!.Release(handle, handle == _current._instance ? 0 : 1);

    [UnmanagedCallersOnly]
    private static Result EnumeratePhysicalDevices(nint instance, uint* count, nint* devices)
    {
        Result result = _current!.Step();
        *count = (uint)_current.Cards.Count;
        for (int i = 0; devices != null && i < *count; i++)
        {
            devices[i] = i + 1;
        }

        return result;
    }

    private static void Fill(nint device, ref PhysicalDeviceProperties properties)
    {
        (string name, PhysicalDeviceType type, _) = _current!.Cards[(int)device - 1];
        properties.ApiVersion = Vk.Version12;
        properties.DeviceType = type;
        properties.Limits.TimestampPeriod = 1;
        properties.Limits.MaxMemoryAllocationCount = _current.MostBlocks;
        fixed (byte* text = properties.DeviceName)
        {
            Encoding.UTF8.GetBytes(name + "\0", new Span<byte>(text, 256));
        }
    }

    [UnmanagedCallersOnly]
    private static void GetProperties(nint device, PhysicalDeviceProperties* properties) => Fill(device, ref *properties);

    [UnmanagedCallersOnly]
    private static void GetProperties2(nint device, PhysicalDeviceProperties2* properties)
    {
        Fill(device, ref properties->Properties);
        for (var next = (BaseOutStructure*)properties->PNext; next != null; next = next->PNext)
        {
            if (next->SType == StructureType.PhysicalDeviceVulkan11Properties)
            {
                ((PhysicalDeviceVulkan11Properties*)next)->MaxMemoryAllocationSize = _current!.GreatestBlock;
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
                ((PhysicalDeviceRayQueryFeaturesKHR*)next)->RayQuery = _current!.Cards[(int)device - 1].HasRayQueries;
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void GetMemory(nint device, PhysicalDeviceMemoryProperties* memory) => Fill(memory);

    [UnmanagedCallersOnly]
    private static void GetMemory2(nint device, PhysicalDeviceMemoryProperties2* memory)
    {
        Fill(&memory->MemoryProperties);
        var budget = (PhysicalDeviceMemoryBudgetPropertiesEXT*)memory->PNext;
        if (_current!.Budget is not var (usable, others) || budget->SType != StructureType.PhysicalDeviceMemoryBudgetPropertiesExt)
        {
            _current.Faults.Add("asked for a budget that the driver does not know");
            return;
        }

        budget->HeapBudget[0] = usable;
        budget->HeapUsage[0] = _current.Taken + others;
    }

    private static void Fill(PhysicalDeviceMemoryProperties* memory)
    {
        const MemoryPropertyFlags Host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        memory->MemoryHeapCount = 2;
        memory->MemoryHeaps[0] = new MemoryHeap { Size = _current!.HeapBytes, Flags = MemoryHeapFlags.DeviceLocalBit };
        memory->MemoryHeaps[1].Size = _current.HeapBytes;
        memory->MemoryTypeCount = 3;
        memory->MemoryTypes[0].PropertyFlags = MemoryPropertyFlags.DeviceLocalBit;
        memory->MemoryTypes[1] = new MemoryType { PropertyFlags = Host, HeapIndex = 1 };
        memory->MemoryTypes[2] = new MemoryType { PropertyFlags = Host | MemoryPropertyFlags.HostCachedBit, HeapIndex = 1 };
        if (_current.HasSmallHeap)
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
        string[] names = ["VK_KHR_acceleration_structure", "VK_KHR_ray_query", "VK_KHR_deferred_host_operations", "VK_EXT_memory_budget"];
        names = _current!.Budget is null ? names[..^1] : names;
        *count = (uint)names.Length;
        for (int i = 0; extensions != null && i < names.Length; i++)
        {
            Encoding.UTF8.GetBytes(names[i] + "\0", new Span<byte>(extensions[i].ExtensionName, 256));
        }

        return Result.Success;
    }

    [UnmanagedCallersOnly]
    private static void GetQueue(nint device, uint family, uint index, nint* queue) => *queue = (nint)index + 1;

    [UnmanagedCallersOnly]
    private static nint GetDeviceProcAddr(nint device, byte* name) =>
        Functions.GetValueOrDefault(Marshal.PtrToStringUTF8((nint)name)!);

    [UnmanagedCallersOnly]
    private static Result Create(nint parent, nint info, nint allocator, ulong* made) => _current!.Make(made);

    [UnmanagedCallersOnly]
    private static Result CreateBuffer(nint device, BufferCreateInfo* info, nint allocator, ulong* made)
    {
        Result result = _current!.Make(made);
        if (result == Result.Success)
        {
            _current._buffers.Add(*made, info->Size);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result CreatePipelines(nint device, ulong cache, uint count, nint infos, nint allocator, ulong* made) =>
        _current!.Make(made);

    [UnmanagedCallersOnly]
    private static Result AllocateMemory(nint device, MemoryAllocateInfo* info, nint allocator, ulong* made)
    {
        // Memory of the card is only accounted for; what the processor sees is real.
        nint memory = info->MemoryTypeIndex is 0 or 3 ? 0 : (nint)NativeMemory.Alloc((nuint)info->AllocationSize);
        Result result = _current!.Make(made, memory);
        if (result != Result.Success)
        {
            NativeMemory.Free((void*)memory);
        }
        else if (info->MemoryTypeIndex == (_current.HasSmallHeap ? 3 : 0))
        {
            _current._blocks.Add(*made, info->AllocationSize);
            _current.Taken += info->AllocationSize;
            _current.MostTaken = Math.Max(_current.MostTaken, _current.Taken);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static void Destroy(nint device, ulong handle, nint allocator) => _current!.Release(handle, int.MaxValue);

    [UnmanagedCallersOnly]
    private static void GetRequirements(nint device, ulong buffer, MemoryRequirements* requirements) =>
        *requirements = new MemoryRequirements
        {
            Size = (_current!._buffers[buffer] + _current.MorePerBuffer + 0xFFFF) & ~0xFFFFUL, Alignment = 16, MemoryTypeBits = 15,
        };

    [UnmanagedCallersOnly]
    private static Result BindMemory(nint device, ulong buffer, ulong memory, ulong offset) => _current!.Step();

    [UnmanagedCallersOnly]
    private static Result MapMemory(nint device, ulong memory, ulong offset, ulong size, uint flags, nint* host)
    {
        *host = _current!._live[memory];
        return _current.Step();
    }

    // The driver promises no more than this, so whoever needs a multiple of 16 or 128 has to see to it.
    [UnmanagedCallersOnly]
    private static ulong GetAddress(nint device, nint info) => 0x10044;

    // These go with their pool.
    [UnmanagedCallersOnly]
    private static Result AllocateFromPool(nint device, nint info, ulong* made)
    {
        *made = ++_current!._last;
        return _current.Step();
    }

    [UnmanagedCallersOnly]
    private static void UpdateSets(nint device, uint writeCount, nint writes, uint copyCount, nint copies)
    {
    }

    [UnmanagedCallersOnly]
    private static Result BeginCommands(nint commands, nint info)
    {
        if (_current!._working.ContainsValue(commands))
        {
            _current.Faults.Add("commands recorded again while the card may still work on them");
        }

        _current._complete.Remove(commands);
        _current._recording.Remove(commands);
        Result result = _current.Step();
        if (result == Result.Success)
        {
            _current._recording.Add(commands);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result EndCommands(nint commands)
    {
        if (!_current!._recording.Remove(commands))
        {
            _current.Faults.Add("commands ended that were not begun");
        }

        Result result = _current.Step();
        if (result == Result.Success)
        {
            _current._complete.Add(commands);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result ResetFences(nint device, uint count, ulong* fence)
    {
        if (_current!._working.ContainsKey(*fence))
        {
            _current.Faults.Add("fence reset while the card may still raise it");
        }

        Result result = _current.Step();
        if (result == Result.Success)
        {
            _current._signalled.Remove(*fence);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static Result Submit(nint queue, uint count, SubmitInfo* submit, ulong fence)
    {
        Result result = _current!.Step();
        if (result == Result.Success)
        {
            result = _current.WhenSubmitting();
        }

        // A loss leaves open whether the card has begun.
        if (result is Result.Success or Result.ErrorDeviceLost)
        {
            var trees = (TimelineSemaphoreSubmitInfo*)submit->PNext;
            ulong after = submit->WaitSemaphoreCount == 0 ? 0 : submit->PWaitSemaphores->Handle;
            ulong builds = submit->SignalSemaphoreCount == 0 ? 0 : submit->PSignalSemaphores->Handle;
            _current.Work.Add((queue, after, builds));
            if (_current._signalled.Contains(fence) || !_current._complete.Remove(submit->PCommandBuffers->Handle))
            {
                _current.Faults.Add("handed over with a fence that is still raised, or with incomplete commands");
            }

            if ((after != 0 && !_current._live.ContainsKey(after)) || (builds != 0 && !_current._live.ContainsKey(builds)))
            {
                _current.Faults.Add("uses a semaphore that has been released");
            }

            if (after != 0 && (!_current._raised.Contains(after) || *trees->PWaitSemaphoreValues != 1
                || *submit->PWaitDstStageMask != PipelineStageFlags.ComputeShaderBit))
            {
                _current.Faults.Add("waits for a tree that nobody builds, or in the wrong stage");
            }

            if (builds != 0 && (!_current._raised.Add(builds) || *trees->PSignalSemaphoreValues != 1))
            {
                _current.Faults.Add("a semaphore is raised twice or to the wrong value");
            }

            _current._working.Add(fence, submit->PCommandBuffers->Handle);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static void BuildTrees(nint commands, uint count, AccelerationStructureBuildGeometryInfoKHR* tree, nint ranges)
    {
        if (tree->ScratchData.DeviceAddress % 128 != 0
            || (tree->Type == AccelerationStructureTypeKHR.TopLevelKhr && tree->PGeometries->Geometry.Instances.Data.DeviceAddress % 16 != 0))
        {
            _current!.Faults.Add("the tree is built from or in memory at the wrong place");
        }
    }

    [UnmanagedCallersOnly]
    private static Result Wait(nint device, uint count, ulong* fence, uint all, ulong nanoseconds)
    {
        if (nanoseconds > 10_000_000_000)
        {
            _current!.Faults.Add("waits for longer than the time limit");
        }

        Result result = _current!.WaitsCanFail ? _current.Step() : Result.Success;
        if (result == Result.Success)
        {
            result = _current.WhenWaiting();
        }

        if (result is Result.Success or Result.ErrorDeviceLost)
        {
            _current._working.Remove(*fence);
            _current._signalled.Add(*fence);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static void GetSizes(
        nint device, uint type, AccelerationStructureBuildGeometryInfoKHR* info, nint counts, AccelerationStructureBuildSizesInfoKHR* sizes)
    {
        sizes->AccelerationStructureSize = 1000;
        sizes->BuildScratchSize = 1000;
    }

    [UnmanagedCallersOnly]
    private static Result GetTimes(
        nint device, ulong pool, uint first, uint count, nuint size, ulong* times, ulong stride, uint flags)
    {
        (times[0], times[1]) = (100, 200);
        return _current!.Step();
    }

    [UnmanagedCallersOnly]
    private static void Record()
    {
    }
}
