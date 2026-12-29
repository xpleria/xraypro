using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Buffer = Silk.NET.Vulkan.Buffer;
using Semaphore = Silk.NET.Vulkan.Semaphore;

/// <summary>A fault that needs no search: the card is gone or does not answer.</summary>
internal sealed class CardGoneException(string message) : Exception(message);

/// <summary>A buffer with memory of its own.</summary>
internal readonly record struct Block(Buffer Buffer, DeviceMemory Memory, ulong Address, nint Host);

/// <summary>All that one thread needs for its batches, and what it asked the driver last.</summary>
internal sealed class Slot
{
    public required int Number;
    public required int Queue;
    public CommandPool Pool;
    public CommandBuffer Commands;
    public Fence Fence;
    public DescriptorSet Set;
    public Block InHere, OutHere, InThere, OutThere;
    public long Submitted;
    private volatile string _call = "";
    private long _since;

    public void Enter(string call)
    {
        _call = call;
        Volatile.Write(ref _since, Stopwatch.GetTimestamp());
    }

    public void Leave() => Volatile.Write(ref _since, 0);

    public string? Hangs(double seconds) => Volatile.Read(ref _since) is var since and > 0
        && Stopwatch.GetElapsedTime(since).TotalSeconds is var passed && passed > seconds
        ? string.Create(CultureInfo.InvariantCulture, $"place {Number}, queue {Queue}: in {_call} for {passed:F1} s")
        : null;
}

/// <summary>Trees of one image, with the semaphore that is raised when they are built.</summary>
internal sealed record Trees(Block Memory, AccelerationStructureKHR Lower, AccelerationStructureKHR Upper, ulong Address, Semaphore Built);

/// <summary>The card, used straight through Vulkan. Nothing here is shared with the library that is under suspicion.</summary>
internal sealed unsafe class Card
{
    private const int Piece = 4 << 20;
    private const ulong Limit = 10_000_000_000;

    private static readonly string[] Extensions =
        ["VK_KHR_acceleration_structure", "VK_KHR_ray_query", "VK_KHR_deferred_host_operations"];

    private readonly Vk _vk = Vk.GetApi();
    private readonly Instance _instance;
    private readonly PhysicalDevice _physical;
    private readonly Device _device;
    private readonly KhrAccelerationStructure _khr;
    private readonly PhysicalDeviceMemoryProperties _memory;
    private readonly uint _family;
    private readonly ulong _scratchAlignment;
    private readonly (Queue Queue, object Gate)[] _queues;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private readonly ShaderModule _shader;
    private readonly Pipeline _pipeline;
    private readonly DescriptorPool _sets;
    private readonly bool _withTree;
    private readonly Slot _sender;
    private readonly Block _staging;

    public Slot[] Slots { get; }

    public string Name { get; }

    public Card(bool withTree, int slots, int queues, string? wanted, int greatest)
    {
        _withTree = withTree;
        var application = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version12 };
        var instanceInfo = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &application };
        Check(_vk.CreateInstance(&instanceInfo, null, out _instance), "vkCreateInstance");

        uint count = 0;
        Check(_vk.EnumeratePhysicalDevices(_instance, &count, null), "vkEnumeratePhysicalDevices");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* first = devices)
        {
            Check(_vk.EnumeratePhysicalDevices(_instance, &count, first), "vkEnumeratePhysicalDevices");
        }

        _physical = devices.FirstOrDefault(device => IsSuitable(device, wanted));
        if (_physical.Handle == 0)
        {
            throw new InvalidOperationException("no suitable card");
        }

        var trees = new PhysicalDeviceAccelerationStructurePropertiesKHR { SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr };
        var driver = new PhysicalDeviceDriverProperties { SType = StructureType.PhysicalDeviceDriverProperties, PNext = &trees };
        var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &driver };
        _vk.GetPhysicalDeviceProperties2(_physical, &properties);
        _scratchAlignment = Math.Max(1, trees.MinAccelerationStructureScratchOffsetAlignment);
        _memory = _vk.GetPhysicalDeviceMemoryProperties(_physical);

        // Queues that only compute, as the desktop does not use them.
        QueueFamilyProperties[] families = Families(_physical);
        int chosen = Array.FindIndex(families, f => (f.QueueFlags & (QueueFlags.ComputeBit | QueueFlags.GraphicsBit)) == QueueFlags.ComputeBit);
        _family = (uint)(chosen >= 0 ? chosen : Array.FindIndex(families, f => (f.QueueFlags & QueueFlags.ComputeBit) != 0));
        uint used = Math.Min((uint)queues, families[_family].QueueCount);
        Name = $"{SilkMarshal.PtrToString((nint)properties.Properties.DeviceName)}, {SilkMarshal.PtrToString((nint)driver.DriverInfo)}, "
            + $"queue family {_family}, {used} queues";

        float* priorities = stackalloc float[8];
        new Span<float>(priorities, 8).Fill(0.5f);
        var queueInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo, QueueFamilyIndex = _family, QueueCount = used, PQueuePriorities = priorities,
        };
        var query = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr, RayQuery = true };
        var tree = new PhysicalDeviceAccelerationStructureFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, AccelerationStructure = true, PNext = &query,
        };
        var twelve = new PhysicalDeviceVulkan12Features
        {
            SType = StructureType.PhysicalDeviceVulkan12Features, BufferDeviceAddress = true, TimelineSemaphore = true, PNext = &tree,
        };
        nint names = SilkMarshal.StringArrayToPtr(Extensions);
        var deviceInfo = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo, PNext = &twelve, QueueCreateInfoCount = 1, PQueueCreateInfos = &queueInfo,
            EnabledExtensionCount = (uint)Extensions.Length, PpEnabledExtensionNames = (byte**)names,
        };
        Check(_vk.CreateDevice(_physical, &deviceInfo, null, out _device), "vkCreateDevice");
        SilkMarshal.Free(names);
        if (!_vk.TryGetDeviceExtension(_instance, _device, out _khr))
        {
            throw new InvalidOperationException("the functions for trees are missing");
        }

        _queues = [.. Enumerable.Range(0, (int)used).Select(i => (_vk.GetDeviceQueue(_device, _family, (uint)i), new object()))];

        // The pipeline.
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[2];
        for (uint i = 0; i < 2; i++)
        {
            bindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit,
            };
        }

        var setInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings };
        Check(_vk.CreateDescriptorSetLayout(_device, &setInfo, null, out _setLayout), "vkCreateDescriptorSetLayout");
        DescriptorSetLayout setLayout = _setLayout;
        var range = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Size = PushBytes };
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &range,
        };
        Check(_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _layout), "vkCreatePipelineLayout");
        using (Stream stream = typeof(Card).Assembly.GetManifestResourceStream(withTree ? "tree.comp.spv" : "plain.comp.spv")!)
        {
            var code = new byte[stream.Length];
            stream.ReadExactly(code);
            fixed (byte* first = code)
            {
                var shaderInfo = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)first };
                Check(_vk.CreateShaderModule(_device, &shaderInfo, null, out _shader), "vkCreateShaderModule");
            }
        }

        nint main = SilkMarshal.StringToPtr("main");
        var pipelineInfo = new ComputePipelineCreateInfo
        {
            SType = StructureType.ComputePipelineCreateInfo, Layout = _layout,
            Stage = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = _shader, PName = (byte*)main,
            },
        };
        Check(_vk.CreateComputePipelines(_device, default, 1, &pipelineInfo, null, out _pipeline), "vkCreateComputePipelines");
        SilkMarshal.Free(main);

        var size = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 2 * (uint)slots };
        var poolInfo = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = (uint)slots, PoolSizeCount = 1, PPoolSizes = &size };
        Check(_vk.CreateDescriptorPool(_device, &poolInfo, null, out _sets), "vkCreateDescriptorPool");

        // One record more for the number behind the inputs, one answer per group behind the outputs.
        ulong inBytes = ((ulong)greatest + 1) * 32, outBytes = (ulong)(greatest + ((greatest + 63) / 64)) * 16;
        const MemoryPropertyFlags Here = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        Slots = new Slot[slots];
        for (int i = 0; i < slots; i++)
        {
            Slot slot = Slots[i] = CreateSlot(i);
            slot.InHere = Allocate(inBytes, BufferUsageFlags.TransferSrcBit, Here);
            slot.OutHere = Allocate(outBytes, BufferUsageFlags.TransferDstBit, Here, MemoryPropertyFlags.HostCachedBit);
            slot.InThere = Allocate(inBytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
            slot.OutThere = Allocate(outBytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.DeviceLocalBit);
            var allocate = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _sets, DescriptorSetCount = 1, PSetLayouts = &setLayout,
            };
            Check(_vk.AllocateDescriptorSets(_device, &allocate, out slot.Set), "vkAllocateDescriptorSets");
            Bind(slot.Set, 0, slot.InThere);
            Bind(slot.Set, 1, slot.OutThere);
        }

        _sender = CreateSlot(slots, queue: 0);
        _staging = Allocate(
            Piece, BufferUsageFlags.TransferSrcBit | BufferUsageFlags.ShaderDeviceAddressBit
            | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr, Here);
    }

    private uint PushBytes => _withTree ? 16u : 8u;

    public IEnumerable<Slot> AllSlots => [.. Slots, _sender];

    // ---- one batch

    /// <summary>Sends the inputs, lets the card compute and brings the answer back into the slot's own memory.</summary>
    public void Compute(Slot slot, ReadOnlySpan<uint> inputs, uint number, Trees? trees)
    {
        int count = inputs.Length / 8, groups = (count + 63) / 64;
        ulong inBytes = ((ulong)count + 1) * 32, outBytes = (ulong)(count + groups) * 16;
        var here = new Span<uint>((void*)slot.InHere.Host, (count + 1) * 8);
        inputs.CopyTo(here);
        here[(count * 8)..].Fill(number);
        new Span<uint>((void*)slot.OutHere.Host, (count + groups) * 4).Fill(uint.MaxValue);

        CommandBuffer commands = slot.Commands;
        Begin(slot);
        var there = new BufferCopy { Size = inBytes };
        _vk.CmdCopyBuffer(commands, slot.InHere.Buffer, slot.InThere.Buffer, 1, &there);
        Barrier(commands, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit);
        _vk.CmdBindPipeline(commands, PipelineBindPoint.Compute, _pipeline);
        DescriptorSet set = slot.Set;
        _vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Compute, _layout, 0, 1, &set, 0, null);
        uint* values = stackalloc uint[4];
        if (trees is null)
        {
            (values[0], values[1]) = ((uint)count, number);
        }
        else
        {
            *(ulong*)values = trees.Address;
            (values[2], values[3]) = ((uint)count, number);
        }

        _vk.CmdPushConstants(commands, _layout, ShaderStageFlags.ComputeBit, 0, PushBytes, values);
        _vk.CmdDispatch(commands, (uint)groups, 1, 1);
        Barrier(commands, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit);
        var back = new BufferCopy { Size = outBytes };
        _vk.CmdCopyBuffer(commands, slot.OutThere.Buffer, slot.OutHere.Buffer, 1, &back);
        Barrier(commands, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
        Run(slot, trees?.Built ?? default, default);
    }

    public static ReadOnlySpan<uint> Answer(Slot slot, int count) => new((void*)slot.OutHere.Host, (count + ((count + 63) / 64)) * 4);

    public static void Spoil(Slot slot, int count) => ((uint*)slot.OutHere.Host)[((count / 2) * 4) + 1] ^= 1;

    // ---- trees

    /// <summary>Sends corners and indices of two parts and builds the trees.</summary>
    public Trees Build(ReadOnlySpan<float> corners1, ReadOnlySpan<uint> indices1, ReadOnlySpan<float> corners2, ReadOnlySpan<uint> indices2)
    {
        ReadOnlySpan<byte> a = MemoryMarshal.AsBytes(corners1), b = MemoryMarshal.AsBytes(indices1);
        ReadOnlySpan<byte> c = MemoryMarshal.AsBytes(corners2), d = MemoryMarshal.AsBytes(indices2);
        ulong atB = (ulong)a.Length, atC = atB + (ulong)b.Length, atD = atC + (ulong)c.Length, bytes = atD + (ulong)d.Length;

        const BufferUsageFlags Input = BufferUsageFlags.TransferDstBit | BufferUsageFlags.ShaderDeviceAddressBit
            | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;
        Block input = Allocate(bytes, Input, MemoryPropertyFlags.DeviceLocalBit);
        Send(a, input, 0);
        Send(b, input, atB);
        Send(c, input, atC);
        Send(d, input, atD);

        AccelerationStructureGeometryKHR* parts = stackalloc AccelerationStructureGeometryKHR[2];
        parts[0] = Part(input.Address, input.Address + atB, (uint)corners1.Length / 3);
        parts[1] = Part(input.Address + atC, input.Address + atD, (uint)corners2.Length / 3);
        uint* counts = stackalloc uint[2];
        (counts[0], counts[1]) = ((uint)indices1.Length / 3, (uint)indices2.Length / 3);
        AccelerationStructureBuildRangeInfoKHR* ranges = stackalloc AccelerationStructureBuildRangeInfoKHR[2];
        ranges[0] = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = counts[0] };
        ranges[1] = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = counts[1] };

        ulong instanceAt = Up(_staging.Address, 16) - _staging.Address;
        var instances = new AccelerationStructureGeometryKHR
        {
            SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr,
        };
        instances.Geometry.Instances = new AccelerationStructureGeometryInstancesDataKHR
        {
            SType = StructureType.AccelerationStructureGeometryInstancesDataKhr,
            Data = new DeviceOrHostAddressConstKHR { DeviceAddress = _staging.Address + instanceAt },
        };

        AccelerationStructureBuildGeometryInfoKHR lower = Info(AccelerationStructureTypeKHR.BottomLevelKhr, 2, parts);
        AccelerationStructureBuildGeometryInfoKHR upper = Info(AccelerationStructureTypeKHR.TopLevelKhr, 1, &instances);
        uint one = 1;
        AccelerationStructureBuildSizesInfoKHR low = Sizes(&lower, counts), high = Sizes(&upper, &one);
        ulong upperAt = Up(low.AccelerationStructureSize, 256);
        Block memory = Allocate(
            upperAt + high.AccelerationStructureSize,
            BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
        Block scratch = Allocate(
            Math.Max(low.BuildScratchSize, high.BuildScratchSize) + _scratchAlignment,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
        lower.ScratchData.DeviceAddress = upper.ScratchData.DeviceAddress = Up(scratch.Address, _scratchAlignment);
        lower.DstAccelerationStructure = Create(lower.Type, memory, 0, low.AccelerationStructureSize);
        upper.DstAccelerationStructure = Create(upper.Type, memory, upperAt, high.AccelerationStructureSize);

        var instance = new AccelerationStructureInstanceKHR { Mask = 0xFF, AccelerationStructureReference = AddressOf(lower.DstAccelerationStructure) };
        instance.Transform.Matrix[0] = instance.Transform.Matrix[5] = instance.Transform.Matrix[10] = 1;
        System.Runtime.CompilerServices.Unsafe.WriteUnaligned((void*)(_staging.Host + (nint)instanceAt), instance);

        var kind = new SemaphoreTypeCreateInfo { SType = StructureType.SemaphoreTypeCreateInfo, SemaphoreType = SemaphoreType.Timeline };
        var semaphoreInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo, PNext = &kind };
        Check(_vk.CreateSemaphore(_device, &semaphoreInfo, null, out Semaphore built), "vkCreateSemaphore");

        const PipelineStageFlags Building = PipelineStageFlags.AccelerationStructureBuildBitKhr;
        const AccessFlags Write = AccessFlags.AccelerationStructureWriteBitKhr, Read = AccessFlags.AccelerationStructureReadBitKhr;
        CommandBuffer commands = _sender.Commands;
        Begin(_sender);
        _khr.CmdBuildAccelerationStructures(commands, 1, &lower, &ranges);
        Barrier(commands, Building, Read | Write, Building, Read | Write);
        var single = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = 1 };
        AccelerationStructureBuildRangeInfoKHR* singles = &single;
        _khr.CmdBuildAccelerationStructures(commands, 1, &upper, &singles);
        Barrier(commands, Building, Write, PipelineStageFlags.ComputeShaderBit, Read);
        Run(_sender, default, built);
        Free(scratch);
        Free(input);
        return new Trees(memory, lower.DstAccelerationStructure, upper.DstAccelerationStructure, AddressOf(upper.DstAccelerationStructure), built);
    }

    public void Release(Trees trees)
    {
        _vk.DestroySemaphore(_device, trees.Built, null);
        _khr.DestroyAccelerationStructure(_device, trees.Upper, null);
        _khr.DestroyAccelerationStructure(_device, trees.Lower, null);
        Free(trees.Memory);
    }

    private void Send(ReadOnlySpan<byte> bytes, Block target, ulong at)
    {
        for (int from = 0; from < bytes.Length; from += Piece)
        {
            ReadOnlySpan<byte> piece = bytes.Slice(from, Math.Min(Piece, bytes.Length - from));
            piece.CopyTo(new Span<byte>((void*)_staging.Host, Piece));
            Begin(_sender);
            var copy = new BufferCopy { DstOffset = at + (ulong)from, Size = (ulong)piece.Length };
            _vk.CmdCopyBuffer(_sender.Commands, _staging.Buffer, target.Buffer, 1, &copy);
            Barrier(
                _sender.Commands, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
                PipelineStageFlags.AccelerationStructureBuildBitKhr, AccessFlags.ShaderReadBit);
            Run(_sender, default, default);
        }
    }

    private static AccelerationStructureGeometryKHR Part(ulong corners, ulong indices, uint count)
    {
        var part = new AccelerationStructureGeometryKHR
        {
            SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.TrianglesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr,
        };
        part.Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR
        {
            SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr, VertexFormat = Format.R32G32B32Sfloat, VertexStride = 12,
            MaxVertex = count - 1, IndexType = IndexType.Uint32,
            VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = corners }, IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indices },
        };
        return part;
    }

    private static AccelerationStructureBuildGeometryInfoKHR Info(AccelerationStructureTypeKHR type, uint count, AccelerationStructureGeometryKHR* parts) => new()
    {
        SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = type, Mode = BuildAccelerationStructureModeKHR.BuildKhr,
        Flags = BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr, GeometryCount = count, PGeometries = parts,
    };

    private AccelerationStructureBuildSizesInfoKHR Sizes(AccelerationStructureBuildGeometryInfoKHR* info, uint* counts)
    {
        var sizes = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        _khr.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, info, counts, &sizes);
        return sizes;
    }

    private AccelerationStructureKHR Create(AccelerationStructureTypeKHR type, Block memory, ulong at, ulong bytes)
    {
        var info = new AccelerationStructureCreateInfoKHR
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = memory.Buffer, Offset = at, Size = bytes, Type = type,
        };
        Check(_khr.CreateAccelerationStructure(_device, &info, null, out AccelerationStructureKHR tree), "vkCreateAccelerationStructureKHR");
        return tree;
    }

    private ulong AddressOf(AccelerationStructureKHR tree)
    {
        var info = new AccelerationStructureDeviceAddressInfoKHR
        {
            SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = tree,
        };
        return _khr.GetAccelerationStructureDeviceAddress(_device, &info);
    }

    private static ulong Up(ulong value, ulong alignment) => (value + alignment - 1) / alignment * alignment;

    // ---- commands

    private void Begin(Slot slot)
    {
        var info = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        slot.Enter("vkBeginCommandBuffer");
        Result result = _vk.BeginCommandBuffer(slot.Commands, &info);
        slot.Leave();
        Check(result, "vkBeginCommandBuffer");
    }

    private void Barrier(CommandBuffer commands, PipelineStageFlags from, AccessFlags written, PipelineStageFlags to, AccessFlags read)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = written, DstAccessMask = read };
        _vk.CmdPipelineBarrier(commands, from, to, 0, 1, &barrier, 0, null, 0, null);
    }

    /// <summary>Set after a wrong or incomplete answer: nothing more is handed to the card.</summary>
    public volatile bool HasStopped;

    private void Run(Slot slot, Semaphore after, Semaphore raises)
    {
        CommandBuffer commands = slot.Commands;
        Fence fence = slot.Fence;
        slot.Enter("vkEndCommandBuffer");
        Check(_vk.EndCommandBuffer(commands), "vkEndCommandBuffer");
        slot.Enter("vkResetFences");
        Check(_vk.ResetFences(_device, 1, &fence), "vkResetFences");

        ulong value = 1;
        PipelineStageFlags stage = PipelineStageFlags.ComputeShaderBit;
        var timeline = new TimelineSemaphoreSubmitInfo
        {
            SType = StructureType.TimelineSemaphoreSubmitInfo, WaitSemaphoreValueCount = after.Handle != 0 ? 1u : 0, PWaitSemaphoreValues = &value,
            SignalSemaphoreValueCount = raises.Handle != 0 ? 1u : 0, PSignalSemaphoreValues = &value,
        };
        var info = new SubmitInfo
        {
            SType = StructureType.SubmitInfo, PNext = &timeline, CommandBufferCount = 1, PCommandBuffers = &commands,
            WaitSemaphoreCount = timeline.WaitSemaphoreValueCount, PWaitSemaphores = &after, PWaitDstStageMask = &stage,
            SignalSemaphoreCount = timeline.SignalSemaphoreValueCount, PSignalSemaphores = &raises,
        };
        (Queue queue, object gate) = _queues[slot.Queue];
        Result result;
        slot.Enter("the lock of the queue");
        lock (gate)
        {
            if (HasStopped)
            {
                slot.Leave();
                throw new CardStoppedException();
            }

            slot.Enter("vkQueueSubmit");
            result = _vk.QueueSubmit(queue, 1, &info, fence);
            Volatile.Write(ref slot.Submitted, Stopwatch.GetTimestamp());
        }

        Check(result, "vkQueueSubmit");
        slot.Enter("vkWaitForFences");
        result = _vk.WaitForFences(_device, 1, &fence, true, Limit);
        slot.Leave();
        Check(result, "vkWaitForFences");
    }

    private static void Check(Result result, string call)
    {
        if (result is Result.ErrorDeviceLost or Result.Timeout)
        {
            throw new CardGoneException($"{(result == Result.Timeout ? "TIMEOUT, the card did not answer in time" : "LOSS")}: {call} returned {result}");
        }

        if (result != Result.Success)
        {
            throw new InvalidOperationException($"{call} returned {result}");
        }
    }

    // ---- start and end

    private Slot CreateSlot(int number, int? queue = null)
    {
        var slot = new Slot { Number = number, Queue = queue ?? number % _queues.Length };
        var pool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _family, Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        Check(_vk.CreateCommandPool(_device, &pool, null, out slot.Pool), "vkCreateCommandPool");
        var commands = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo, CommandPool = slot.Pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1,
        };
        Check(_vk.AllocateCommandBuffers(_device, &commands, out slot.Commands), "vkAllocateCommandBuffers");
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
        Check(_vk.CreateFence(_device, &fence, null, out slot.Fence), "vkCreateFence");
        return slot;
    }

    private void Bind(DescriptorSet set, uint binding, Block block)
    {
        var buffer = new DescriptorBufferInfo { Buffer = block.Buffer, Range = Vk.WholeSize };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = binding, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    private Block Allocate(ulong bytes, BufferUsageFlags usage, MemoryPropertyFlags needed, MemoryPropertyFlags better = 0)
    {
        var bufferInfo = new BufferCreateInfo { SType = StructureType.BufferCreateInfo, Size = bytes, Usage = usage, SharingMode = SharingMode.Exclusive };
        Check(_vk.CreateBuffer(_device, &bufferInfo, null, out Buffer buffer), "vkCreateBuffer");
        MemoryRequirements wanted;
        _vk.GetBufferMemoryRequirements(_device, buffer, &wanted);
        int type = Type(wanted.MemoryTypeBits, needed | better);
        type = type < 0 ? Type(wanted.MemoryTypeBits, needed) : type;
        if (type < 0)
        {
            throw new InvalidOperationException("no memory of the kind that is needed");
        }

        bool hasAddress = (usage & BufferUsageFlags.ShaderDeviceAddressBit) != 0;
        var flags = new MemoryAllocateFlagsInfo { SType = StructureType.MemoryAllocateFlagsInfo, Flags = MemoryAllocateFlags.DeviceAddressBit };
        var info = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo, PNext = hasAddress ? &flags : null, AllocationSize = wanted.Size, MemoryTypeIndex = (uint)type,
        };
        Check(_vk.AllocateMemory(_device, &info, null, out DeviceMemory memory), "vkAllocateMemory");
        Check(_vk.BindBufferMemory(_device, buffer, memory, 0), "vkBindBufferMemory");
        void* host = null;
        if ((needed & MemoryPropertyFlags.HostVisibleBit) != 0)
        {
            Check(_vk.MapMemory(_device, memory, 0, Vk.WholeSize, 0, &host), "vkMapMemory");
        }

        var addressInfo = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = buffer };
        return new Block(buffer, memory, hasAddress ? _vk.GetBufferDeviceAddress(_device, &addressInfo) : 0, (nint)host);
    }

    private int Type(uint allowed, MemoryPropertyFlags wanted)
    {
        for (int i = 0; i < _memory.MemoryTypeCount; i++)
        {
            if ((allowed & (1u << i)) != 0 && (_memory.MemoryTypes[i].PropertyFlags & wanted) == wanted)
            {
                return i;
            }
        }

        return -1;
    }

    private void Free(Block block)
    {
        _vk.DestroyBuffer(_device, block.Buffer, null);
        _vk.FreeMemory(_device, block.Memory, null);
    }

    private QueueFamilyProperties[] Families(PhysicalDevice device)
    {
        uint count = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(device, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* first = families)
        {
            _vk.GetPhysicalDeviceQueueFamilyProperties(device, &count, first);
        }

        return families;
    }

    private bool IsSuitable(PhysicalDevice device, string? wanted)
    {
        PhysicalDeviceProperties properties = _vk.GetPhysicalDeviceProperties(device);
        string name = SilkMarshal.PtrToString((nint)properties.DeviceName) ?? "";
        if (wanted is null ? properties.DeviceType != PhysicalDeviceType.DiscreteGpu : !name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (properties.ApiVersion < (uint)Vk.Version12 || !Extensions.All(extension => _vk.IsDeviceExtensionPresent(device, extension)))
        {
            return false;
        }

        var query = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr };
        var tree = new PhysicalDeviceAccelerationStructureFeaturesKHR { SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, PNext = &query };
        var twelve = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features, PNext = &tree };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &twelve };
        _vk.GetPhysicalDeviceFeatures2(device, &features);
        return query.RayQuery && tree.AccelerationStructure && twelve.BufferDeviceAddress && twelve.TimelineSemaphore;
    }

    /// <summary>Releases everything. Only for a card that works.</summary>
    public void Close()
    {
        Check(_vk.DeviceWaitIdle(_device), "vkDeviceWaitIdle");
        foreach (Slot slot in AllSlots)
        {
            _vk.DestroyFence(_device, slot.Fence, null);
            _vk.DestroyCommandPool(_device, slot.Pool, null);
        }

        foreach (Slot slot in Slots)
        {
            Free(slot.InHere);
            Free(slot.OutHere);
            Free(slot.InThere);
            Free(slot.OutThere);
        }

        Free(_staging);
        _vk.DestroyDescriptorPool(_device, _sets, null);
        _vk.DestroyPipeline(_device, _pipeline, null);
        _vk.DestroyShaderModule(_device, _shader, null);
        _vk.DestroyPipelineLayout(_device, _layout, null);
        _vk.DestroyDescriptorSetLayout(_device, _setLayout, null);
        _vk.DestroyDevice(_device, null);
        _vk.DestroyInstance(_instance, null);
    }
}

/// <summary>Another batch had an incomplete answer, so this one was not handed to the card.</summary>
internal sealed class CardStoppedException() : Exception("not handed to the card, because another answer was wrong or incomplete");
