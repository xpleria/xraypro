// Throwaway probe: does a software Vulkan device answer ray queries, and are the answers right?
// Usage: Probe <shader.spv> <address|bound> <terrain cells per side> <threads>
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Xpleria.Xraypro.Sar.Tracing;
using Buffer = Silk.NET.Vulkan.Buffer;

string shader = args[0];
bool bound = args[1] == "bound";
int side = int.Parse(args[2]), threads = int.Parse(args[3]);

// 600 triangles above a square of terrain, 100 m wide, with some cells that have no data.
var random = new Random(7);
float F(double low, double high) => (float)(low + (random.NextDouble() * (high - low)));
var corners = new Vector3[1800];
for (int i = 0; i < corners.Length; i += 3)
{
    var middle = new Vector3(F(-45, 45), F(-45, 45), F(5, 25));
    for (int k = 0; k < 3; k++) corners[i + k] = middle + new Vector3(F(-4, 4), F(-4, 4), F(-4, 4));
}

uint[] indices = [.. Enumerable.Range(0, corners.Length).Select(i => (uint)i)];
var heights = new float[(side + 1) * (side + 1)];
for (int i = 0; i < heights.Length; i++) heights[i] = i % 97 == 5 && Environment.GetEnvironmentVariable("HOLES") != "none" ? float.NaN : F(0, 3 * 40.0 / side);
var geometry = new RayGeometry(corners, indices, new HeightField(new Vector2(-50, -50), 100f / side, side, side, heights));

var rays = new Ray[32_768];
for (int i = 0; i < rays.Length; i++)
{
    var from = new Vector3(F(-60, 60), F(-60, 60), F(40, 60));
    var to = new Vector3(F(-50, 50), F(-50, 50), 0);
    rays[i] = new Ray(from, 0, Vector3.Normalize(to - from), i % 50 == 0 ? 20f : 1000f);
}

await using IRayScene processor = await new ProcessorRayTracer().PrepareAsync(geometry, default);
var nearest = new RayHit[rays.Length];
var any = new RayHit[rays.Length];
await processor.TraceAsync(rays, nearest, RayQuery.Nearest, default);
await processor.TraceAsync(rays, any, RayQuery.AnyHit, default);

Say("start");
using var card = new Card(File.ReadAllBytes(shader), bound);
Say($"device {card.Name}, scratch alignment {card.ScratchAlignment}, queues {card.Queues}");
long start = Stopwatch.GetTimestamp();
card.Send(geometry);
Say($"tree of {(indices.Length / 3) + (2L * side * side):N0} triangles built in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");

int bad = 0;
void Places(RayHit[] hits)
{
    int lostFree = 0, lostGround = 0, extraFree = 0, extraGround = 0, atHole = 0;
    var shown = new List<string>();
    for (int i = 0; i < hits.Length; i++)
    {
        RayHit a = nearest[i], b = hits[i];
        if (a.IsMiss == b.IsMiss) continue;
        RayHit c = a.IsMiss ? b : a;
        bool ground = c.PrimitiveId >= 600;
        if (a.IsMiss) { if (ground) extraGround++; else extraFree++; } else { if (ground) lostGround++; else lostFree++; }
        Vector3 at = rays[i].Origin + (c.Distance * rays[i].Direction);
        int row = Math.Clamp((int)((at.Y + 50) * side / 100), 0, side - 1), column = Math.Clamp((int)((at.X + 50) * side / 100), 0, side - 1);
        bool hole = false;
        for (int r = Math.Max(0, row - 1); r <= Math.Min(side, row + 2); r++)
            for (int k = Math.Max(0, column - 1); k <= Math.Min(side, column + 2); k++) hole |= float.IsNaN(heights[(r * (side + 1)) + k]);
        if (hole) atHole++;
        if (shown.Count < 5) shown.Add($"id {c.PrimitiveId} at {at.X:F2} {at.Y:F2} {at.Z:F2} cell {row} {column} hole near {hole}");
    }

    Say($"card misses: free {lostFree}, ground {lostGround}; card hits instead: free {extraFree}, ground {extraGround}; near a hole {atHole}; {string.Join("; ", shown)}");
}

start = Stopwatch.GetTimestamp();
Task[] work = [.. Enumerable.Range(0, threads).Select(n => Task.Factory.StartNew(() =>
{
    for (int round = 0; round < 4; round++)
    {
        var hits = new RayHit[rays.Length];
        card.Trace(rays, hits, false);
        int wrong = Compare("nearest", nearest, hits, n == 0 && round == 0);
        if (n == 0 && round == 0) Places(hits);
        card.Trace(rays, hits, true);
        int miss = 0;
        for (int i = 0; i < hits.Length; i++) if (hits[i].IsMiss != any[i].IsMiss) miss++;
        if (n == 0 && round == 0) Say($"any: {any.Count(h => !h.IsMiss):N0} hits expected, {miss} rays differ");
        Interlocked.Add(ref bad, wrong + miss);
    }
}, TaskCreationOptions.LongRunning))];
await Task.WhenAll(work);
Say($"{threads} threads, {threads * 8} batches in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");
card.Dispose();
Say(bad == 0 ? "PASSED" : $"WRONG: {bad} rays");
return bad == 0 ? 0 : 3;

static void Say(string text) { Console.WriteLine(text); Console.Out.Flush(); }

static int Compare(string name, RayHit[] right, RayHit[] card, bool print)
{
    int one = 0, far = 0, other = 0, same = 0; double greatest = 0; string example = "";
    for (int i = 0; i < right.Length; i++)
    {
        RayHit a = right[i], b = card[i];
        if (a.IsMiss && b.IsMiss) { same++; continue; }
        if (a.IsMiss != b.IsMiss) { one++; example = $"{a} | {b}"; continue; }
        double apart = Math.Abs(a.Distance - b.Distance);
        greatest = Math.Max(greatest, apart);
        if (apart > 0.001) { far++; example = $"{a} | {b}"; }
        else if (a.PrimitiveId != b.PrimitiveId) { other++; example = example == "" ? $"{a} | {b}" : example; }
        else same++;
    }

    if (print) Say($"{name}: {right.Count(h => !h.IsMiss):N0} hits expected, same {same:N0}, hit against miss {one}, above 1 mm {far}, other triangle at the same distance {other}, greatest difference {greatest:E1} m {example}");
    return one + far;
}

internal sealed unsafe class Card : IDisposable
{
    private readonly Vk _vk = Vk.GetApi();
    private readonly KhrAccelerationStructure _trees;
    private readonly Instance _instance;
    private readonly Device _device;
    private readonly Queue _queue;
    private readonly uint _family;
    private readonly bool _bound;
    private readonly PhysicalDeviceMemoryProperties _memory;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly object _gate = new();
    private readonly List<Block> _blocks = [];
    private AccelerationStructureKHR _low, _high;
    private ulong _address;
    private uint _second;
    private bool _gone;

    public string Name { get; }
    public uint ScratchAlignment { get; }
    public uint Queues { get; }

    public Card(byte[] code, bool bound)
    {
        _bound = bound;
        var app = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version12 };
        var make = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &app };
        Check(_vk.CreateInstance(in make, null, out _instance));
        uint n = 0;
        Check(_vk.EnumeratePhysicalDevices(_instance, &n, null));
        if (n == 0) throw new InvalidOperationException("no Vulkan device");
        var all = new PhysicalDevice[n];
        fixed (PhysicalDevice* p = all) Check(_vk.EnumeratePhysicalDevices(_instance, &n, p));
        PhysicalDevice physical = all[0];
        var trees = new PhysicalDeviceAccelerationStructurePropertiesKHR { SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr };
        var driver = new PhysicalDeviceDriverProperties { SType = StructureType.PhysicalDeviceDriverProperties, PNext = &trees };
        var about = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &driver };
        _vk.GetPhysicalDeviceProperties2(physical, &about);
        ScratchAlignment = trees.MinAccelerationStructureScratchOffsetAlignment;
        Name = $"{Marshal.PtrToStringUTF8((nint)about.Properties.DeviceName)}, {about.Properties.DeviceType}, {Marshal.PtrToStringUTF8((nint)driver.DriverInfo)}";
        _vk.GetPhysicalDeviceMemoryProperties(physical, out _memory);

        _vk.GetPhysicalDeviceQueueFamilyProperties(physical, &n, null);
        var families = new QueueFamilyProperties[n];
        fixed (QueueFamilyProperties* p = families) _vk.GetPhysicalDeviceQueueFamilyProperties(physical, &n, p);
        _family = (uint)Array.FindIndex(families, f => f.QueueFlags.HasFlag(QueueFlags.ComputeBit));
        Queues = families[_family].QueueCount;
        float priority = 1;
        var queue = new DeviceQueueCreateInfo { SType = StructureType.DeviceQueueCreateInfo, QueueFamilyIndex = _family, QueueCount = 1, PQueuePriorities = &priority };
        string[] names = ["VK_KHR_acceleration_structure", "VK_KHR_ray_query", "VK_KHR_deferred_host_operations"];
        nint extensions = SilkMarshal.StringArrayToPtr(names);
        var query = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr, RayQuery = true };
        var tree = new PhysicalDeviceAccelerationStructureFeaturesKHR { SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, AccelerationStructure = true, PNext = &query };
        var twelve = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features, BufferDeviceAddress = true, PNext = &tree };
        var device = new DeviceCreateInfo { SType = StructureType.DeviceCreateInfo, QueueCreateInfoCount = 1, PQueueCreateInfos = &queue, PNext = &twelve, EnabledExtensionCount = 3, PpEnabledExtensionNames = (byte**)extensions };
        Check(_vk.CreateDevice(physical, in device, null, out _device));
        SilkMarshal.Free(extensions);
        if (!_vk.TryGetDeviceExtension(_instance, _device, out _trees)) throw new InvalidOperationException("no search trees");
        _vk.GetDeviceQueue(_device, _family, 0, out _queue);

        uint count = bound ? 3u : 2u;
        var bindings = stackalloc DescriptorSetLayoutBinding[3];
        for (uint i = 0; i < 3; i++)
            bindings[i] = new DescriptorSetLayoutBinding { Binding = i, DescriptorType = i == 2 ? DescriptorType.AccelerationStructureKhr : DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
        var setLayout = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = count, PBindings = bindings };
        Check(_vk.CreateDescriptorSetLayout(_device, in setLayout, null, out _setLayout));
        var push = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Size = 20 };
        DescriptorSetLayout sets = _setLayout;
        var layout = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &sets, PushConstantRangeCount = 1, PPushConstantRanges = &push };
        Check(_vk.CreatePipelineLayout(_device, in layout, null, out _layout));
        ShaderModule module;
        fixed (byte* c = code)
        {
            var shader = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)c };
            Check(_vk.CreateShaderModule(_device, in shader, null, out module));
        }

        fixed (byte* main = "main\0"u8)
        {
            var pipeline = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = _layout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = main },
            };
            Check(_vk.CreateComputePipelines(_device, default, 1, in pipeline, null, out _pipeline));
        }

        _vk.DestroyShaderModule(_device, module, null);
        Console.WriteLine("pipeline made");
    }

    private static void Check(Result r, [CallerArgumentExpression(nameof(r))] string what = "")
    { if (r != Result.Success) throw new InvalidOperationException($"{r}: {what}"); }

    private struct Block { public Buffer Buffer; public DeviceMemory Memory; public byte* At; }

    private Block Allocate(ulong bytes, BufferUsageFlags usage, bool mapped)
    {
        var b = new Block();
        var make = new BufferCreateInfo { SType = StructureType.BufferCreateInfo, Size = bytes, Usage = usage | BufferUsageFlags.ShaderDeviceAddressBit };
        Check(_vk.CreateBuffer(_device, in make, null, out b.Buffer));
        _vk.GetBufferMemoryRequirements(_device, b.Buffer, out MemoryRequirements needs);
        MemoryPropertyFlags wanted = mapped ? MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit : MemoryPropertyFlags.DeviceLocalBit;
        uint type = 0;
        while ((needs.MemoryTypeBits & (1u << (int)type)) == 0 || (_memory.MemoryTypes[(int)type].PropertyFlags & wanted) != wanted)
            if (++type >= _memory.MemoryTypeCount) throw new InvalidOperationException("no memory");
        var flags = new MemoryAllocateFlagsInfo { SType = StructureType.MemoryAllocateFlagsInfo, Flags = MemoryAllocateFlags.DeviceAddressBit };
        var memory = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, PNext = &flags, AllocationSize = needs.Size, MemoryTypeIndex = type };
        Check(_vk.AllocateMemory(_device, in memory, null, out b.Memory));
        Check(_vk.BindBufferMemory(_device, b.Buffer, b.Memory, 0));
        if (mapped) { void* at; Check(_vk.MapMemory(_device, b.Memory, 0, Vk.WholeSize, 0, &at)); b.At = (byte*)at; }
        return b;
    }

    private void Free(Block b) { _vk.DestroyBuffer(_device, b.Buffer, null); _vk.FreeMemory(_device, b.Memory, null); }

    private ulong Address(Buffer b)
    {
        var info = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = b };
        return _vk.GetBufferDeviceAddress(_device, in info);
    }

    private delegate void Fill(CommandBuffer c);

    private void Run(Fill fill)
    {
        var pool = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = _family };
        Check(_vk.CreateCommandPool(_device, in pool, null, out CommandPool p));
        var one = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = p, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
        Check(_vk.AllocateCommandBuffers(_device, in one, out CommandBuffer c));
        var signal = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
        Check(_vk.CreateFence(_device, in signal, null, out Fence f));
        var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        Check(_vk.BeginCommandBuffer(c, in begin));
        fill(c);
        Check(_vk.EndCommandBuffer(c));
        var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &c };
        lock (_gate) Check(_vk.QueueSubmit(_queue, 1, in submit, f));
        Check(_vk.WaitForFences(_device, 1, in f, true, 60_000_000_000));
        _vk.DestroyFence(_device, f, null);
        _vk.DestroyCommandPool(_device, p, null);
    }

    private void Barrier(CommandBuffer c, PipelineStageFlags from, AccessFlags wrote, PipelineStageFlags to, AccessFlags reads)
    {
        var b = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = wrote, DstAccessMask = reads };
        _vk.CmdPipelineBarrier(c, from, to, 0, 1, in b, 0, null, 0, null);
    }

    public void Send(RayGeometry g)
    {
        HeightField t = g.Terrain!;
        int wide = t.Columns + 1;
        var ground = new Vector3[(t.Rows + 1) * wide];
        for (int r = 0; r <= t.Rows; r++)
            for (int k = 0; k < wide; k++)
            {
                float h = t.Heights.Span[(r * wide) + k];
                ground[(r * wide) + k] = new Vector3(float.IsNaN(h) ? float.NaN : t.Origin.X + (k * t.Spacing), t.Origin.Y + (r * t.Spacing), h);
            }

        if (Environment.GetEnvironmentVariable("HOLES") == "cut") ground[0] = new Vector3(t.Origin.X, t.Origin.Y, 0);
        bool whole = Environment.GetEnvironmentVariable("HOLES") is "cell" or "cellnan";
        var hole = new bool[ground.Length];
        for (int i = 0; i < ground.Length; i++) hole[i] = float.IsNaN(ground[i].X);
        if (Environment.GetEnvironmentVariable("HOLES") == "cell")
            for (int i = 0; i < ground.Length; i++)
                if (hole[i]) ground[i] = new Vector3(t.Origin.X + (i % wide * t.Spacing), t.Origin.Y + (i / wide * t.Spacing), 0);
        var cells = new uint[t.Rows * t.Columns * 6];
        for (int r = 0, o = 0; r < t.Rows; r++)
            for (int k = 0; k < t.Columns; k++)
            {
                uint a = (uint)((r * wide) + k), b = a + (uint)wide;
                int first = o;
                if (whole && (hole[a] || hole[a + 1] || hole[b] || hole[b + 1]))
                {
                    uint to = hole[a] ? a : hole[a + 1] ? a + 1 : hole[b] ? b : b + 1;
                    for (int s = 0; s < 6; s++) cells[o++] = to;
                    continue;
                }

                cells[o++] = a; cells[o++] = a + 1; cells[o++] = b + 1; cells[o++] = a; cells[o++] = b + 1; cells[o++] = b;
                if (Environment.GetEnvironmentVariable("HOLES") != "cut") continue;
                for (int s = first; s < o; s += 3)
                    if (float.IsNaN(ground[cells[s]].X) || float.IsNaN(ground[cells[s + 1]].X) || float.IsNaN(ground[cells[s + 2]].X))
                        cells[s] = cells[s + 1] = cells[s + 2] = 0;
            }

        Block Put(ReadOnlySpan<byte> bytes, BufferUsageFlags usage)
        {
            Block host = Allocate((ulong)bytes.Length, BufferUsageFlags.TransferSrcBit, true);
            Block local = Allocate((ulong)bytes.Length, usage | BufferUsageFlags.TransferDstBit, false);
            bytes.CopyTo(new Span<byte>(host.At, bytes.Length));
            var copy = new BufferCopy { Size = (ulong)bytes.Length };
            Run(c => { BufferCopy one = copy; _vk.CmdCopyBuffer(c, host.Buffer, local.Buffer, 1, in one); });
            Free(host);
            return local;
        }

        const BufferUsageFlags Input = BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;
        Block[] input =
        [
            Put(MemoryMarshal.AsBytes(g.Vertices.Span), Input), Put(MemoryMarshal.AsBytes(g.Indices.Span), Input),
            Put(MemoryMarshal.AsBytes(ground.AsSpan()), Input), Put(MemoryMarshal.AsBytes(cells.AsSpan()), Input),
        ];
        Console.WriteLine("scene sent");

        var parts = stackalloc AccelerationStructureGeometryKHR[2];
        var ranges = stackalloc AccelerationStructureBuildRangeInfoKHR[2];
        var counts = stackalloc uint[2];
        for (int i = 0; i < 2; i++)
        {
            counts[i] = (uint)(i == 0 ? g.Indices.Length : cells.Length) / 3;
            ranges[i] = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = counts[i] };
            parts[i] = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.TrianglesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr };
            parts[i].Geometry.Triangles = new AccelerationStructureGeometryTrianglesDataKHR
            {
                SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr, VertexFormat = Format.R32G32B32Sfloat, VertexStride = 12,
                MaxVertex = (uint)(i == 0 ? g.Vertices.Length : ground.Length) - 1, IndexType = IndexType.Uint32,
                VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = Address(input[2 * i].Buffer) },
                IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = Address(input[(2 * i) + 1].Buffer) },
            };
        }

        _second = counts[0];
        _low = Build(AccelerationStructureTypeKHR.BottomLevelKhr, 2, parts, counts, ranges);
        Console.WriteLine("lower tree built");
        foreach (Block b in input) Free(b);

        var about = new AccelerationStructureDeviceAddressInfoKHR { SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = _low };
        var instance = new uint[16];
        instance[0] = instance[5] = instance[10] = BitConverter.SingleToUInt32Bits(1f);
        instance[12] = 0xFF000000;
        ulong low = _trees.GetAccelerationStructureDeviceAddress(_device, &about);
        instance[14] = (uint)low; instance[15] = (uint)(low >> 32);
        Block single = Put(MemoryMarshal.AsBytes(instance.AsSpan()), Input);
        var top = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr, GeometryType = GeometryTypeKHR.InstancesKhr, Flags = GeometryFlagsKHR.OpaqueBitKhr };
        top.Geometry.Instances = new AccelerationStructureGeometryInstancesDataKHR { SType = StructureType.AccelerationStructureGeometryInstancesDataKhr, Data = new DeviceOrHostAddressConstKHR { DeviceAddress = Address(single.Buffer) } };
        uint n = 1;
        var range = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = 1 };
        _high = Build(AccelerationStructureTypeKHR.TopLevelKhr, 1, &top, &n, &range);
        Free(single);
        about.AccelerationStructure = _high;
        _address = _trees.GetAccelerationStructureDeviceAddress(_device, &about);
        Console.WriteLine("upper tree built");
    }

    private AccelerationStructureKHR Build(AccelerationStructureTypeKHR type, uint count, AccelerationStructureGeometryKHR* parts, uint* counts, AccelerationStructureBuildRangeInfoKHR* ranges)
    {
        var info = new AccelerationStructureBuildGeometryInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = type, Mode = BuildAccelerationStructureModeKHR.BuildKhr,
            Flags = Environment.GetEnvironmentVariable("TREE") == "trace" ? BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr : BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr, GeometryCount = count, PGeometries = parts,
        };
        var size = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        _trees.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, &info, counts, &size);
        Block storage = Allocate(size.AccelerationStructureSize, BufferUsageFlags.AccelerationStructureStorageBitKhr, false);
        _blocks.Add(storage);
        ulong step = Math.Max(1, ScratchAlignment);
        Block scratch = Allocate(size.BuildScratchSize + step, BufferUsageFlags.StorageBufferBit, false);
        var make = new AccelerationStructureCreateInfoKHR { SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = storage.Buffer, Size = size.AccelerationStructureSize, Type = type };
        Check(_trees.CreateAccelerationStructure(_device, in make, null, out AccelerationStructureKHR tree));
        info.DstAccelerationStructure = tree;
        info.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = (Address(scratch.Buffer) + step - 1) / step * step };
        AccelerationStructureBuildGeometryInfoKHR* i = &info;
        Run(c =>
        {
            Barrier(c, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.AccelerationStructureBuildBitKhr, AccessFlags.ShaderReadBit | AccessFlags.AccelerationStructureReadBitKhr);
            AccelerationStructureBuildRangeInfoKHR* r = ranges;
            _trees.CmdBuildAccelerationStructures(c, 1, i, &r);
            Barrier(c, PipelineStageFlags.AccelerationStructureBuildBitKhr, AccessFlags.AccelerationStructureWriteBitKhr, PipelineStageFlags.AccelerationStructureBuildBitKhr | PipelineStageFlags.ComputeShaderBit, AccessFlags.AccelerationStructureReadBitKhr);
        });
        Free(scratch);
        return tree;
    }

    public void Trace(Ray[] rays, RayHit[] hits, bool any)
    {
        ulong raySize = (ulong)rays.Length * 32, hitSize = (ulong)rays.Length * 16;
        Block send = Allocate(raySize, BufferUsageFlags.TransferSrcBit, true), near = Allocate(raySize, BufferUsageFlags.TransferDstBit | BufferUsageFlags.StorageBufferBit, false);
        Block result = Allocate(hitSize, BufferUsageFlags.TransferSrcBit | BufferUsageFlags.StorageBufferBit, false), back = Allocate(hitSize, BufferUsageFlags.TransferDstBit, true);
        MemoryMarshal.AsBytes(rays.AsSpan()).CopyTo(new Span<byte>(send.At, (int)raySize));

        var sizes = stackalloc DescriptorPoolSize[2];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 2 };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = 1 };
        var pool = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = _bound ? 2u : 1u, PPoolSizes = sizes };
        Check(_vk.CreateDescriptorPool(_device, in pool, null, out DescriptorPool sets));
        DescriptorSetLayout layout = _setLayout;
        var make = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = sets, DescriptorSetCount = 1, PSetLayouts = &layout };
        Check(_vk.AllocateDescriptorSets(_device, in make, out DescriptorSet set));
        var infos = stackalloc DescriptorBufferInfo[2];
        infos[0] = new DescriptorBufferInfo { Buffer = near.Buffer, Range = Vk.WholeSize };
        infos[1] = new DescriptorBufferInfo { Buffer = result.Buffer, Range = Vk.WholeSize };
        AccelerationStructureKHR high = _high;
        var tree = new WriteDescriptorSetAccelerationStructureKHR { SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &high };
        var writes = stackalloc WriteDescriptorSet[3];
        for (uint i = 0; i < 2; i++)
            writes[i] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = i, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &infos[i] };
        writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, PNext = &tree, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.AccelerationStructureKhr };
        _vk.UpdateDescriptorSets(_device, _bound ? 3u : 2u, writes, 0, null);

        uint count = (uint)rays.Length;
        Run(c =>
        {
            var there = new BufferCopy { Size = raySize };
            _vk.CmdCopyBuffer(c, send.Buffer, near.Buffer, 1, in there);
            Barrier(c, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit);
            _vk.CmdBindPipeline(c, PipelineBindPoint.Compute, _pipeline);
            DescriptorSet s = set;
            _vk.CmdBindDescriptorSets(c, PipelineBindPoint.Compute, _layout, 0, 1, in s, 0, null);
            uint* push = stackalloc uint[5] { (uint)_address, (uint)(_address >> 32), count, any ? 1u : 0u, _second };
            _vk.CmdPushConstants(c, _layout, ShaderStageFlags.ComputeBit, 0, 20, push);
            _vk.CmdDispatch(c, (count + 63) / 64, 1, 1);
            Barrier(c, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit);
            var home = new BufferCopy { Size = hitSize };
            _vk.CmdCopyBuffer(c, result.Buffer, back.Buffer, 1, in home);
            Barrier(c, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
        });
        new Span<byte>(back.At, (int)hitSize).CopyTo(MemoryMarshal.AsBytes(hits.AsSpan()));
        _vk.DestroyDescriptorPool(_device, sets, null);
        Free(send); Free(near); Free(result); Free(back);
    }

    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        _trees.DestroyAccelerationStructure(_device, _high, null);
        _trees.DestroyAccelerationStructure(_device, _low, null);
        foreach (Block b in _blocks) Free(b);
        _vk.DestroyPipeline(_device, _pipeline, null);
        _vk.DestroyPipelineLayout(_device, _layout, null);
        _vk.DestroyDescriptorSetLayout(_device, _setLayout, null);
        _vk.DestroyDevice(_device, null);
        _vk.DestroyInstance(_instance, null);
    }
}
