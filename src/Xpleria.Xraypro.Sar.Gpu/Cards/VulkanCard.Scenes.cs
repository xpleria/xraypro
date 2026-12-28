using System.Diagnostics;
using System.Runtime.CompilerServices;
using Silk.NET.Vulkan;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>Sends scenes and builds their search trees.</summary>
internal sealed unsafe partial class VulkanCard
{
    // A whole number of terrain cells.
    private const int PieceBytes = (16 << 20) / CardGeometry.LeastRoom * CardGeometry.LeastRoom;

    // Vulkan wants the upper tree at a multiple of this.
    private const ulong TreeAlignment = 256;

    // And the entries of an upper tree at a multiple of this.
    private const ulong InstanceAlignment = 16;

    private readonly (Recorder Recorder, Block Memory) _sender;

    private sealed class Scene(Owned owned, Semaphore built, ulong tree, uint triangles) : ICardScene
    {
        /// <summary>Raised by the card when the tree is ready.</summary>
        public Semaphore Built => built;

        /// <summary>Where the card finds the tree.</summary>
        public ulong Tree => tree;

        public uint Triangles => triangles;

        public void Dispose() => owned.Dispose();
    }

    private (Recorder, Block) CreateSender() => (CreateRecorder(0), Allocate(
        _owned, PieceBytes,
        BufferUsageFlags.TransferSrcBit | BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr,
        MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit));

    public ICardScene Send(CardGeometry geometry, CancellationToken ct)
    {
        _failure.ThrowIfFailed();
        ct.ThrowIfCancellationRequested();
        if (geometry.Triangles + (ulong)geometry.TerrainTriangles > _greatestTree)
        {
            throw new Tracing.RayTracerException("The scene is too large for the graphics card.");
        }

        var kept = new Owned(this);
        using var passing = new Owned(this);
        try
        {
            return Send(geometry, kept, passing, ct);
        }
        catch
        {
            kept.Dispose();
            throw;
        }
    }

    private Scene Send(CardGeometry geometry, Owned kept, Owned passing, CancellationToken ct)
    {
        // The driver names the sizes from the numbers alone; the addresses follow.
        AccelerationStructureGeometryKHR* parts = stackalloc AccelerationStructureGeometryKHR[2];
        AccelerationStructureBuildRangeInfoKHR* ranges = stackalloc AccelerationStructureBuildRangeInfoKHR[2];
        uint* counts = stackalloc uint[2];
        uint partCount = 0;
        if (geometry.Triangles > 0)
        {
            parts[partCount] = Triangles(geometry.Vertices);
            counts[partCount++] = geometry.Triangles;
        }

        if (geometry.TerrainTriangles > 0)
        {
            parts[partCount] = Triangles(geometry.TerrainCorners);
            counts[partCount++] = geometry.TerrainTriangles;
        }

        for (uint i = 0; i < partCount; i++)
        {
            ranges[i] = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = counts[i] };
        }

        ulong instanceAt = Align(_sender.Memory.Address, InstanceAlignment) - _sender.Memory.Address;

        // Vulkan has trees in two levels. The upper one holds the lower one once, as it is.
        var instances = new AccelerationStructureGeometryKHR
        {
            SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr,
            Flags = GeometryFlagsKHR.OpaqueBitKhr,
            Geometry = new AccelerationStructureGeometryDataKHR
            {
                Instances = new AccelerationStructureGeometryInstancesDataKHR
                {
                    SType = StructureType.AccelerationStructureGeometryInstancesDataKhr,
                    Data = new DeviceOrHostAddressConstKHR { DeviceAddress = _sender.Memory.Address + instanceAt },
                },
            },
        };
        AccelerationStructureBuildGeometryInfoKHR lower = Tree(AccelerationStructureTypeKHR.BottomLevelKhr, partCount, parts);
        AccelerationStructureBuildGeometryInfoKHR upper = Tree(AccelerationStructureTypeKHR.TopLevelKhr, 1, &instances);
        uint one = 1;
        AccelerationStructureBuildSizesInfoKHR lowerSize = Sizes(&lower, counts);
        AccelerationStructureBuildSizesInfoKHR upperSize = Sizes(&upper, &one);

        ulong upperAt = Align(lowerSize.AccelerationStructureSize, TreeAlignment);
        Block trees = Allocate(
            kept, upperAt + upperSize.AccelerationStructureSize,
            BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.DeviceLocalBit);
        Block scratch = Allocate(
            passing, Math.Max(lowerSize.BuildScratchSize, upperSize.BuildScratchSize) + _scratchAlignment,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);
        Block input = Allocate(
            passing, (ulong)geometry.Bytes,
            BufferUsageFlags.TransferDstBit | BufferUsageFlags.ShaderDeviceAddressBit
                | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr,
            MemoryPropertyFlags.DeviceLocalBit);

        long start = Stopwatch.GetTimestamp();
        Copy(geometry, input, ct);
        long sent = Stopwatch.GetTimestamp();

        uint part = 0;
        if (geometry.Triangles > 0)
        {
            Place(ref parts[part++], input.Address, input.Address + (ulong)geometry.IndicesAt);
        }

        if (geometry.TerrainTriangles > 0)
        {
            Place(ref parts[part], input.Address + (ulong)geometry.CornersAt, input.Address + (ulong)geometry.CellsAt);
        }

        ulong scratchAddress = Align(scratch.Address, _scratchAlignment);
        lower.ScratchData = upper.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = scratchAddress };
        lower.DstAccelerationStructure = CreateTree(kept, lower.Type, trees, 0, lowerSize.AccelerationStructureSize);
        upper.DstAccelerationStructure = CreateTree(kept, upper.Type, trees, upperAt, upperSize.AccelerationStructureSize);

        // The right place for the card need not be one for the processor.
        Unsafe.WriteUnaligned((void*)(_sender.Memory.Host + (nint)instanceAt), Instance(AddressOf(lower.DstAccelerationStructure)));

        ct.ThrowIfCancellationRequested();
        Semaphore built = CreateSemaphore(kept);
        Build(&lower, ranges, &upper, built);
        if (_settings.Clock is { } clock)
        {
            Interlocked.Add(ref clock.Sending, sent - start);
            Interlocked.Add(ref clock.Building, Stopwatch.GetTimestamp() - sent);
        }

        return new Scene(kept, built, AddressOf(upper.DstAccelerationStructure), geometry.Triangles);
    }

    private void Copy(CardGeometry geometry, Block target, CancellationToken ct)
    {
        (Recorder recorder, Block memory) = _sender;
        for (long at = 0; at < geometry.Bytes;)
        {
            ct.ThrowIfCancellationRequested();
            int bytes = geometry.Write(at, new Span<byte>((void*)memory.Host, PieceBytes));
            Begin(recorder);
            var piece = new BufferCopy { DstOffset = (ulong)at, Size = (ulong)bytes };
            _vk.CmdCopyBuffer(recorder.Commands, memory.Buffer, target.Buffer, 1, &piece);
            Barrier(
                recorder, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
                PipelineStageFlags.AccelerationStructureBuildBitKhr, AccessFlags.ShaderReadBit);
            Run(recorder);
            at += bytes;
        }
    }

    private void Build(
        AccelerationStructureBuildGeometryInfoKHR* lower, AccelerationStructureBuildRangeInfoKHR* ranges,
        AccelerationStructureBuildGeometryInfoKHR* upper, Semaphore built)
    {
        Recorder recorder = _sender.Recorder;
        const AccessFlags Both = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.AccelerationStructureWriteBitKhr;
        Begin(recorder);
        _trees.CmdBuildAccelerationStructures(recorder.Commands, 1, lower, &ranges);
        Barrier(
            recorder, PipelineStageFlags.AccelerationStructureBuildBitKhr, Both,
            PipelineStageFlags.AccelerationStructureBuildBitKhr, Both);
        var range = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = 1 };
        AccelerationStructureBuildRangeInfoKHR* single = &range;
        _trees.CmdBuildAccelerationStructures(recorder.Commands, 1, upper, &single);
        Barrier(
            recorder, PipelineStageFlags.AccelerationStructureBuildBitKhr, AccessFlags.AccelerationStructureWriteBitKhr,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.AccelerationStructureReadBitKhr);
        Run(recorder, builds: built);
    }

    private static ulong Align(ulong value, ulong alignment) => (value + alignment - 1) / alignment * alignment;

    private static AccelerationStructureGeometryKHR Triangles(uint corners) => new()
    {
        SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.TrianglesKhr,
        Flags = GeometryFlagsKHR.OpaqueBitKhr,
        Geometry = new AccelerationStructureGeometryDataKHR
        {
            Triangles = new AccelerationStructureGeometryTrianglesDataKHR
            {
                SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr, VertexFormat = Format.R32G32B32Sfloat,
                VertexStride = 3 * sizeof(float), MaxVertex = corners - 1, IndexType = IndexType.Uint32,
            },
        },
    };

    private static void Place(ref AccelerationStructureGeometryKHR part, ulong corners, ulong indices)
    {
        part.Geometry.Triangles.VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = corners };
        part.Geometry.Triangles.IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indices };
    }

    // Quick to build rather than quick to search: every image brings a new scene.
    private static AccelerationStructureBuildGeometryInfoKHR Tree(
        AccelerationStructureTypeKHR type, uint count, AccelerationStructureGeometryKHR* parts) => new()
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = type,
            Mode = BuildAccelerationStructureModeKHR.BuildKhr, Flags = BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr,
            GeometryCount = count, PGeometries = parts,
        };

    // Not turned, not moved and seen by every ray.
    private static AccelerationStructureInstanceKHR Instance(ulong tree)
    {
        var instance = new AccelerationStructureInstanceKHR { Mask = 0xFF, AccelerationStructureReference = tree };
        instance.Transform.Matrix[0] = instance.Transform.Matrix[5] = instance.Transform.Matrix[10] = 1;
        return instance;
    }

    private AccelerationStructureBuildSizesInfoKHR Sizes(AccelerationStructureBuildGeometryInfoKHR* tree, uint* counts)
    {
        var sizes = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        _trees.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, tree, counts, &sizes);
        return sizes;
    }

    private AccelerationStructureKHR CreateTree(Owned owner, AccelerationStructureTypeKHR type, Block memory, ulong at, ulong bytes)
    {
        var info = new AccelerationStructureCreateInfoKHR
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = memory.Buffer, Offset = at, Size = bytes, Type = type,
        };
        Check(_trees.CreateAccelerationStructure(_device, &info, null, out AccelerationStructureKHR tree));
        owner.Add(() => _trees.DestroyAccelerationStructure(_device, tree, null));
        return tree;
    }

    private ulong AddressOf(AccelerationStructureKHR tree)
    {
        var info = new AccelerationStructureDeviceAddressInfoKHR
        {
            SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = tree,
        };
        return _trees.GetAccelerationStructureDeviceAddress(_device, &info);
    }
}
