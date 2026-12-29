using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Xpleria.Xraypro.Sar.Tracing;
using Buffer = Silk.NET.Vulkan.Buffer;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>A card used through Vulkan: choice, start, memory and commands. The other parts send scenes and trace.</summary>
internal sealed unsafe partial class VulkanCard : ICard
{
    private const int MostQueues = 8;

    // Tells how much memory other programs leave.
    private const string Budget = "VK_EXT_memory_budget";

    // Of what the driver says the application can use. The rest is for what others take between a look and the use.
    private const double UsableShare = 0.8;

    private static readonly string[] Extensions =
        ["VK_KHR_acceleration_structure", "VK_KHR_ray_query", "VK_KHR_deferred_host_operations"];

    // A card that does not answer may still work, so the driver must stay loaded.
    private static readonly ConcurrentBag<VulkanCard> SilentCards = [];

    private readonly CardSettings _settings;
    private readonly Owned _owned;
    private readonly Vk _vk;
    private readonly KhrAccelerationStructure _trees;
    private readonly Device _device;
    private readonly uint _family;
    // The gates are plain objects, because waiting for a limited time is written differently for a Lock on .NET 8.
    private readonly (Queue Queue, object Gate)[] _queues;
    private readonly PhysicalDevice _physical;
    private readonly PhysicalDeviceMemoryProperties _memory;
    private readonly int _heap;
    private readonly bool _knowsBudget;
    private readonly ulong _greatestBlock;
    private readonly ulong _greatestTree;
    private readonly ulong _scratchAlignment;
    private readonly uint _mostBlocks;
    private int _blocks;

    // Memory taken from the card's heap; never less than what is really taken.
    private long _taken;
    private volatile CardFailure _failure;

    /// <summary>Starts the card.</summary>
    /// <param name="load">Loads Vulkan.</param>
    /// <param name="wanted">Part of the name of the card, or null.</param>
    /// <param name="settings">The settings of the tracer.</param>
    /// <exception cref="RayTracerException">There is no suitable card, or it does not start.</exception>
    public VulkanCard(Func<Vk> load, string? wanted, CardSettings settings)
    {
        _settings = settings;
        _owned = new Owned(this);
        CardCall.NoteStart(this);
        try
        {
            _vk = Load(load);
            _owned.Add(() => Driver("unloading Vulkan").Dispose());
            Instance instance = CreateInstance();
            PhysicalDevice physical = Choose(instance, wanted);

            _physical = physical;
            _memory = Driver().GetPhysicalDeviceMemoryProperties(physical);
            _heap = LargestHeap(_memory);
            _knowsBudget = Driver().IsDeviceExtensionPresent(physical, Budget);
            var trees = new PhysicalDeviceAccelerationStructurePropertiesKHR
            {
                SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr,
            };
            var blocks = new PhysicalDeviceVulkan11Properties { SType = StructureType.PhysicalDeviceVulkan11Properties, PNext = &trees };
            var driver = new PhysicalDeviceDriverProperties { SType = StructureType.PhysicalDeviceDriverProperties, PNext = &blocks };
            var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &driver };
            Driver().GetPhysicalDeviceProperties2(physical, &properties);
            _greatestBlock = blocks.MaxMemoryAllocationSize;
            _greatestTree = trees.MaxPrimitiveCount;
            _scratchAlignment = Math.Max(1, trees.MinAccelerationStructureScratchOffsetAlignment);
            _mostBlocks = properties.Properties.Limits.MaxMemoryAllocationCount;
            _tick = properties.Properties.Limits.TimestampPeriod;
            Name = $"{Text(properties.Properties.DeviceName)}, {Text(driver.DriverName)} {Text(driver.DriverInfo)}".TrimEnd();

            (_family, uint queues, _tickBits) = ComputeFamily(physical) ?? default;
            _device = CreateDevice(physical, queues);
            _queues = new (Queue, object)[queues];
            for (uint i = 0; i < queues; i++)
            {
                _queues[i] = (Driver().GetDeviceQueue(_device, _family, i), new object());
            }

            _trees = new KhrAccelerationStructure(new LamdaNativeContext(name => Driver().GetDeviceProcAddr(_device, name)));
            _owned.Add(() => Trees("unloading the functions for trees").Dispose());
            _sender = CreateSender();
            (_layout, _pipeline) = CreatePipeline(out DescriptorSetLayout set);
            _times = settings.Clock is not null && _tickBits > 0 ? CreateTimes() : default;
            CreateSlots(set);
            if (settings.Witness is { } witness)
            {
                _back = witness.ReadsBack ? Allocate(_owned, PieceBytes, BufferUsageFlags.TransferDstBit, Here, Cached) : default;
                witness.Ask = Ask;
            }

            OwnBytes = _taken;
        }
        catch (Exception exception)
        {
            _owned.Dispose();

            // The loader reports a missing library or function in several ways, and none of them may end the application.
            if (exception is RayTracerException or OutOfMemoryException)
            {
                throw;
            }

            throw new RayTracerException("The graphics card could not be started.", exception);
        }
    }

    public string Name { get; }

    public CardFailure Failure => _failure;

    public long OwnBytes { get; }

    public long TakenBytes => Volatile.Read(ref _taken);

    public long ReadLimit(long earlier)
    {
        ulong size = _memory.MemoryHeaps[_heap].Size;
        if (!_knowsBudget)
        {
            return (long)(size / 2) - earlier;
        }

        var budget = new PhysicalDeviceMemoryBudgetPropertiesEXT { SType = StructureType.PhysicalDeviceMemoryBudgetPropertiesExt };
        var memory = new PhysicalDeviceMemoryProperties2 { SType = StructureType.PhysicalDeviceMemoryProperties2, PNext = &budget };
        long before = Volatile.Read(ref _taken);
        Driver().GetPhysicalDeviceMemoryProperties2(_physical, &memory);

        // The driver speaks of the whole process. What others in it use, such as a second tracer or a card that failed, is
        // not for this one. The greater of two readings, because a scene may be sent or released meanwhile.
        long others = (long)budget.HeapUsage[_heap] - Math.Max(before, Volatile.Read(ref _taken));

        // What it says is an estimate, so what is known to be held counts in any case.
        return (long)(budget.HeapBudget[_heap] * UsableShare) - Math.Max(earlier, others);
    }

    private static int LargestHeap(in PhysicalDeviceMemoryProperties memory)
    {
        int largest = 0;
        ulong most = 0;
        for (int i = 0; i < memory.MemoryHeapCount; i++)
        {
            MemoryHeap heap = memory.MemoryHeaps[i];
            if ((heap.Flags & MemoryHeapFlags.DeviceLocalBit) != 0 && heap.Size > most)
            {
                (largest, most) = (i, heap.Size);
            }
        }

        return largest;
    }

    public void GiveUp() => Fail(CardFailure.Silent);

    public void Dispose() => _owned.Dispose();

    // Every call of the driver goes through one of these two, which note it first. A thread that comes back after the card
    // has been given up gets no further.
    private Vk Driver([CallerMemberName] string where = "", [CallerLineNumber] int line = 0)
    {
        Enter(where, line);
        return _vk;
    }

    private KhrAccelerationStructure Trees([CallerMemberName] string where = "", [CallerLineNumber] int line = 0)
    {
        Enter(where, line);
        return _trees;
    }

    private void Enter(string where, int line)
    {
        CardCall.Note(where, line);

        // Last, to leave the shortest time in which the card can be given up unnoticed. A call made in that time is one
        // more that may hang. It harms nothing, because nothing of such a card is ever released.
        if (_failure == CardFailure.Silent)
        {
            _failure.ThrowIfFailed();
        }
    }

    private static string Text(byte* text) => SilkMarshal.PtrToString((nint)text) ?? "";

    private static Vk Load(Func<Vk> load)
    {
        try
        {
            CardCall.Note();
            return load();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new RayTracerException("Vulkan is not installed on this machine.", exception);
        }
    }

    private Instance CreateInstance()
    {
        var application = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version12 };
        var info = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &application };
        Result result = Driver().CreateInstance(&info, null, out Instance instance);
        if (result == Result.ErrorIncompatibleDriver)
        {
            throw new RayTracerException("There is no graphics card with a suitable driver.");
        }

        Check(result);
        _owned.Add(() => Driver().DestroyInstance(instance, null));
        return instance;
    }

    private PhysicalDevice Choose(Instance instance, string? wanted)
    {
        uint count = 0;
        Check(Driver().EnumeratePhysicalDevices(instance, &count, null));
        var all = new PhysicalDevice[count];
        fixed (PhysicalDevice* first = all)
        {
            if (count > 0)
            {
                Check(Driver().EnumeratePhysicalDevices(instance, &count, first));
            }
        }

        List<(PhysicalDevice Device, PhysicalDeviceType Type, string Name)> cards = [.. all.Take((int)count).Select(device =>
        {
            PhysicalDeviceProperties properties = Driver().GetPhysicalDeviceProperties(device);
            return (device, properties.DeviceType, Text(properties.DeviceName));
        })];
        Require(cards, "There is no graphics card with a suitable driver.");
        cards.RemoveAll(card => card.Type == PhysicalDeviceType.Cpu && !_settings.AllowSoftware);
        Require(cards, "The only graphics card is emulated in software.");
        cards.RemoveAll(card => !card.Name.Contains(wanted ?? "", StringComparison.OrdinalIgnoreCase));
        Require(cards, "There is no graphics card with the name that was asked for.");
        cards.RemoveAll(card => !IsSuitable(card.Device));
        Require(cards, "The graphics card or its driver does not support ray queries.");
        return cards.MinBy(card => card.Type switch
        {
            PhysicalDeviceType.DiscreteGpu => 0,
            PhysicalDeviceType.IntegratedGpu => 1,
            _ => 2,
        }).Device;

        static void Require<T>(List<T> left, string reason)
        {
            if (left.Count == 0)
            {
                throw new RayTracerException(reason);
            }
        }
    }

    private bool IsSuitable(PhysicalDevice device)
    {
        if (Driver().GetPhysicalDeviceProperties(device).ApiVersion < Vk.Version12
            || !Extensions.All(name => Driver().IsDeviceExtensionPresent(device, name)))
        {
            return false;
        }

        var queries = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr };
        var trees = new PhysicalDeviceAccelerationStructureFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, PNext = &queries,
        };
        var twelve = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features, PNext = &trees };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &twelve };
        Driver().GetPhysicalDeviceFeatures2(device, &features);
        return queries.RayQuery && trees.AccelerationStructure && twelve.BufferDeviceAddress && twelve.TimelineSemaphore
            && ComputeFamily(device) is not null;
    }

    // Prefers queues that only compute: the desktop does not use them.
    private (uint Family, uint Queues, uint ClockBits)? ComputeFamily(PhysicalDevice device)
    {
        uint count = 0;
        Driver().GetPhysicalDeviceQueueFamilyProperties(device, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* first = families)
        {
            Driver().GetPhysicalDeviceQueueFamilyProperties(device, &count, first);
        }

        int chosen = Array.FindIndex(families, family =>
            (family.QueueFlags & (QueueFlags.ComputeBit | QueueFlags.GraphicsBit)) == QueueFlags.ComputeBit);
        if (chosen < 0)
        {
            chosen = Array.FindIndex(families, family => (family.QueueFlags & QueueFlags.ComputeBit) != 0);
        }

        return chosen < 0
            ? null
            : ((uint)chosen, Math.Min((uint)_settings.Queues, families[chosen].QueueCount), families[chosen].TimestampValidBits);
    }

    private Device CreateDevice(PhysicalDevice physical, uint queues)
    {
        float* priorities = stackalloc float[MostQueues];
        new Span<float>(priorities, MostQueues).Fill(0.5f);
        var queue = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo, QueueFamilyIndex = _family, QueueCount = queues, PQueuePriorities = priorities,
        };
        var queries = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr, RayQuery = true };
        var trees = new PhysicalDeviceAccelerationStructureFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, AccelerationStructure = true, PNext = &queries,
        };
        var twelve = new PhysicalDeviceVulkan12Features
        {
            SType = StructureType.PhysicalDeviceVulkan12Features, BufferDeviceAddress = true, TimelineSemaphore = true, PNext = &trees,
        };
        string[] extensions = _knowsBudget ? [.. Extensions, Budget] : Extensions;
        nint names = SilkMarshal.StringArrayToPtr(extensions);
        try
        {
            var info = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo, PNext = &twelve, QueueCreateInfoCount = 1, PQueueCreateInfos = &queue,
                EnabledExtensionCount = (uint)extensions.Length, PpEnabledExtensionNames = (byte**)names,
            };
            Check(Driver().CreateDevice(physical, &info, null, out Device device));
            _owned.Add(() => Driver().DestroyDevice(device, null));
            return device;
        }
        finally
        {
            SilkMarshal.Free(names);
        }
    }

    /// <summary>A piece of memory with its buffer.</summary>
    /// <param name="Buffer">The buffer over the whole of it.</param>
    /// <param name="Host">Where the processor sees it; 0 if it does not.</param>
    /// <param name="Address">Where the card sees it; 0 unless its use needs that.</param>
    /// <param name="Bytes">Its size.</param>
    private readonly record struct Block(Buffer Buffer, nint Host, ulong Address, long Bytes);

    // Only the driver knows how much memory a buffer needs, and it says so once there is one.
    private (Buffer Buffer, MemoryRequirements Requirements) CreateBuffer(Owned owner, ulong bytes, BufferUsageFlags usage)
    {
        RequireSize(bytes);
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo, Size = bytes, Usage = usage, SharingMode = SharingMode.Exclusive,
        };
        Check(Driver().CreateBuffer(_device, &info, null, out Buffer buffer));
        owner.Add(() => Driver().DestroyBuffer(_device, buffer, null));

        MemoryRequirements requirements = Driver().GetBufferMemoryRequirements(_device, buffer);
        RequireSize(requirements.Size);
        return (buffer, requirements);
    }

    private Block Allocate(
        Owned owner, ulong bytes, BufferUsageFlags usage, MemoryPropertyFlags needed, MemoryPropertyFlags better = 0)
    {
        (Buffer buffer, MemoryRequirements requirements) = CreateBuffer(owner, bytes, usage);
        bool addressed = (usage & BufferUsageFlags.ShaderDeviceAddressBit) != 0;
        var flags = new MemoryAllocateFlagsInfo
        {
            SType = StructureType.MemoryAllocateFlagsInfo, Flags = MemoryAllocateFlags.DeviceAddressBit,
        };
        var request = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo, PNext = addressed ? &flags : null, AllocationSize = requirements.Size,
            MemoryTypeIndex = MemoryType(requirements, needed | better)
                ?? MemoryType(requirements, needed)
                ?? throw new RayTracerException("The graphics card has no memory of the kind and size that is needed."),
        };

        // Vulkan leaves counting the blocks to the application.
        if (Interlocked.Increment(ref _blocks) > _mostBlocks)
        {
            Interlocked.Decrement(ref _blocks);
            throw new RayTracerException("There are too many scenes on the graphics card.");
        }

        long size = (long)requirements.Size;
        long taken = _memory.MemoryTypes[(int)request.MemoryTypeIndex].HeapIndex == _heap ? size : 0;
        Interlocked.Add(ref _taken, taken);
        Result result = Driver().AllocateMemory(_device, &request, null, out DeviceMemory memory);
        if (result != Result.Success)
        {
            GiveBack();
        }

        Check(result);
        owner.Add(() =>
        {
            Driver().FreeMemory(_device, memory, null);
            GiveBack();
        });
        Check(Driver().BindBufferMemory(_device, buffer, memory, 0));

        void* host = null;
        if ((needed & MemoryPropertyFlags.HostVisibleBit) != 0)
        {
            // Freeing the memory ends this as well.
            Check(Driver().MapMemory(_device, memory, 0, Vk.WholeSize, 0, &host));
        }

        ulong address = 0;
        if (addressed)
        {
            var place = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = buffer };
            address = Driver().GetBufferDeviceAddress(_device, &place);
        }

        return new Block(buffer, (nint)host, address, size);

        void GiveBack()
        {
            Interlocked.Decrement(ref _blocks);
            Interlocked.Add(ref _taken, -taken);
        }
    }

    private void RequireSize(ulong bytes)
    {
        if (bytes > _greatestBlock)
        {
            throw new RayTracerException("The scene is too large for the graphics card.");
        }
    }

    // Memory for the card itself comes only from the heap whose limit is checked. Some cards have a second, small one.
    private uint? MemoryType(MemoryRequirements requirements, MemoryPropertyFlags wanted)
    {
        for (int i = 0; i < _memory.MemoryTypeCount; i++)
        {
            MemoryType type = _memory.MemoryTypes[i];
            if ((wanted & MemoryPropertyFlags.DeviceLocalBit) != 0 && type.HeapIndex != _heap)
            {
                continue;
            }

            if ((requirements.MemoryTypeBits & (1u << i)) != 0 && (type.PropertyFlags & wanted) == wanted
                && _memory.MemoryHeaps[(int)type.HeapIndex].Size >= requirements.Size)
            {
                return (uint)i;
            }
        }

        return null;
    }

    /// <summary>Records commands and waits for them. Belongs to one thread at a time.</summary>
    private sealed class Recorder
    {
        public required CommandBuffer Commands { get; init; }

        public required Fence Fence { get; init; }

        public required int Queue { get; init; }

        /// <summary>Set while the card may be working on the commands.</summary>
        public bool IsBusy { get; set; }
    }

    private Recorder CreateRecorder(int queue)
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _family, Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        Check(Driver().CreateCommandPool(_device, &poolInfo, null, out CommandPool pool));
        _owned.Add(() => Driver().DestroyCommandPool(_device, pool, null));

        var commandsInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo, CommandPool = pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1,
        };
        CommandBuffer commands;
        Check(Driver().AllocateCommandBuffers(_device, &commandsInfo, &commands));

        var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
        Check(Driver().CreateFence(_device, &fenceInfo, null, out Fence fence));
        _owned.Add(() => Driver().DestroyFence(_device, fence, null));
        return new Recorder { Commands = commands, Fence = fence, Queue = queue % _queues.Length };
    }

    // Starts at 0. The card raises it to 1 when a tree is ready, and any number of batches can wait for that.
    private Semaphore CreateSemaphore(Owned owner)
    {
        var type = new SemaphoreTypeCreateInfo { SType = StructureType.SemaphoreTypeCreateInfo, SemaphoreType = SemaphoreType.Timeline };
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo, PNext = &type };
        Check(Driver().CreateSemaphore(_device, &info, null, out Semaphore semaphore));
        owner.Add(() => Driver().DestroySemaphore(_device, semaphore, null));
        return semaphore;
    }

    private void Begin(Recorder recorder)
    {
        // Another thread may have found that the card has failed.
        _failure.ThrowIfFailed();
        var info = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        Check(Driver().BeginCommandBuffer(recorder.Commands, &info));
    }

    /// <summary>Hands the commands to the card and sleeps until it has finished them.</summary>
    /// <param name="recorder">The commands.</param>
    /// <param name="after">Belongs to the tree that must be ready first, if any.</param>
    /// <param name="builds">Belongs to the tree that is ready afterwards, if any.</param>
    private void Run(Recorder recorder, Semaphore after = default, Semaphore builds = default)
    {
        CommandBuffer commands = recorder.Commands;
        Fence fence = recorder.Fence;
        Check(Driver().EndCommandBuffer(commands));
        Check(Driver().ResetFences(_device, 1, &fence));

        // Tree and batch may use different queues. Only a semaphore makes what one queue wrote visible to another; that the
        // processor has waited for the first is not enough.
        ulong ready = 1;
        PipelineStageFlags reader = PipelineStageFlags.ComputeShaderBit;
        var trees = new TimelineSemaphoreSubmitInfo
        {
            SType = StructureType.TimelineSemaphoreSubmitInfo, WaitSemaphoreValueCount = after.Handle != 0 ? 1u : 0, PWaitSemaphoreValues = &ready,
            SignalSemaphoreValueCount = builds.Handle != 0 ? 1u : 0, PSignalSemaphoreValues = &ready,
        };
        var info = new SubmitInfo
        {
            SType = StructureType.SubmitInfo, PNext = &trees, CommandBufferCount = 1, PCommandBuffers = &commands,
            WaitSemaphoreCount = trees.WaitSemaphoreValueCount, PWaitSemaphores = &after, PWaitDstStageMask = &reader,
            SignalSemaphoreCount = trees.SignalSemaphoreValueCount, PSignalSemaphores = &builds,
        };
        (Queue queue, object gate) = _queues[recorder.Queue];
        Result submitted;
        CardCall.Note();

        // Not for ever: the one inside may hang in the driver, and then this thread must not stay with it.
        while (!Monitor.TryEnter(gate, TimeSpan.FromMilliseconds(100)))
        {
            if (_failure == CardFailure.Silent)
            {
                _failure.ThrowIfFailed();
            }
        }

        try
        {
            _failure.ThrowIfFailed();
            if (_settings.Witness is { HasStopped: true })
            {
                throw new Tracing.RayTracerException("The trial has stopped after a finding.");
            }

            submitted = Driver().QueueSubmit(queue, 1, &info, fence);
            if (submitted == Result.ErrorDeviceLost)
            {
                // Noted before the next one gets the queue. Another queue may still be given work at this moment, which
                // Vulkan allows: it answers that the card is lost.
                Fail(CardFailure.Lost);
            }
        }
        finally
        {
            Monitor.Exit(gate);
        }

        // After a loss the card may have begun nevertheless, so that is waited for like any other work.
        if (submitted != Result.ErrorDeviceLost)
        {
            Check(submitted);
        }

        recorder.IsBusy = true;
        Result result = Driver().WaitForFences(_device, 1, &fence, true, (ulong)_settings.TimeLimit.TotalNanoseconds);
        if (result is not (Result.Success or Result.ErrorDeviceLost))
        {
            // Too late, or the wait itself failed. Either way nobody knows whether the card still works on it.
            Fail(CardFailure.Silent);
        }

        // Lost means finished as well. After a wait that failed the recorder stays busy, so nobody uses it again.
        recorder.IsBusy = result is not (Result.Success or Result.ErrorDeviceLost);
        Check(result);

        // On a card that was lost meanwhile, through whatever call, the results are worth nothing.
        _failure.ThrowIfFailed();
    }

    private void Barrier(
        Recorder recorder, PipelineStageFlags from, AccessFlags written, PipelineStageFlags to, AccessFlags used)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = written, DstAccessMask = used };
        Driver().CmdPipelineBarrier(recorder.Commands, from, to, 0, 1, &barrier, 0, null, 0, null);
    }

    private void Fail(CardFailure failure)
    {
        lock (_owned)
        {
            // A card that does not answer stays that, whatever the driver says later.
            if (_failure == CardFailure.Silent)
            {
                return;
            }

            _failure = failure;
            if (failure == CardFailure.Silent)
            {
                SilentCards.Add(this);
            }
        }
    }

    private void Check(Result result, [CallerArgumentExpression(nameof(result))] string call = "")
    {
        if (result == Result.Success)
        {
            return;
        }

        if (result == Result.ErrorDeviceLost)
        {
            Fail(CardFailure.Lost);
        }

        string reason = _failure != CardFailure.None ? _failure.Message()
            : result is Result.ErrorOutOfDeviceMemory or Result.ErrorOutOfHostMemory ? "The graphics card has not enough memory."
            : "The driver of the graphics card reported an error.";
        throw new RayTracerException(reason, new InvalidOperationException($"{result}: {call}"));
    }
}
