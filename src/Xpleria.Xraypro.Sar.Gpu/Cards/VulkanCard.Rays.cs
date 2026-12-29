using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>Traces batches of rays.</summary>
internal sealed unsafe partial class VulkanCard
{
    // Rays handled side by side by one group of the shader.
    private const int GroupSize = 64;

    private const ulong RayBytes = 32;
    private const ulong HitBytes = 16;
    private const ulong BatchRayBytes = CardSettings.GreatestBatch * RayBytes;
    private const ulong BatchHitBytes = CardSettings.GreatestBatch * HitBytes;

    // What a witness needs behind them.
    private const ulong ProofBytes = CardSettings.GreatestBatch / GroupSize * HitBytes;

    private const MemoryPropertyFlags Here = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;

    // The processor reads what comes back, which is slow unless its caches hold it.
    private const MemoryPropertyFlags Cached = MemoryPropertyFlags.HostCachedBit;

    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly ConcurrentStack<Slot> _slots = new();

    // Only for measuring.
    private readonly QueryPool _times;
    private readonly double _tick;
    private readonly uint _tickBits;

    /// <summary>All that one batch needs on its way. Rays and hits lie first in main memory, then on the card.</summary>
    private sealed record Slot(
        int Number, Recorder Recorder, Block RaysHere, Block HitsHere, Block RaysThere, Block HitsThere, DescriptorSet Set)
    {
        /// <summary>For the rays that a witness reads back.</summary>
        public Block RaysBack { get; init; }

        /// <summary>Its last answer was not complete, and the trial ends with that.</summary>
        public bool IsSuspect { get; set; }
    }

    private bool ReadsBack => _settings.Witness is { ReadsBack: true };

    /// <summary>The values that go to the shader with each batch, in its order.</summary>
    private readonly record struct Batch(ulong Tree, uint Count, uint Any, uint Triangles, uint Number);

    public void Trace(ICardScene scene, RayBatch batch, bool any)
    {
        _failure.ThrowIfFailed();
        if (_settings.Witness is { HasStopped: true })
        {
            throw new RayTracerException("The trial has stopped after an answer that was not complete.");
        }

        if (!_slots.TryPop(out Slot? slot))
        {
            // A slot is missing only if the card failed while it worked on one.
            _failure.ThrowIfFailed();
            throw new InvalidOperationException("More batches at once than there are places.");
        }

        try
        {
            Trace(slot, (Scene)scene, batch, any);
        }
        finally
        {
            if (!slot.Recorder.IsBusy && !slot.IsSuspect)
            {
                _slots.Push(slot);
            }
        }
    }

    private void Trace(Slot slot, Scene scene, RayBatch batch, bool any)
    {
        long start = Stopwatch.GetTimestamp();
        int count = batch.Count;
        batch.CopyRaysTo(new Span<Ray>((void*)slot.RaysHere.Host, count));

        int groups = (count + GroupSize - 1) / GroupSize;
        CardWitness? witness = _settings.Witness;
        uint number = witness?.Next() ?? 0;
        ulong raysSent = (ulong)count * RayBytes, hitsSent = (ulong)count * HitBytes;
        if (witness is not null)
        {
            new Span<uint>((void*)(slot.RaysHere.Host + (nint)raysSent), (int)RayBytes / sizeof(uint)).Fill(number);
            raysSent += RayBytes;
            hitsSent += (ulong)groups * HitBytes;
            new Span<byte>((void*)slot.HitsHere.Host, (int)hitsSent).Fill(byte.MaxValue);
        }

        long copied = Stopwatch.GetTimestamp();

        Recorder recorder = slot.Recorder;
        CommandBuffer commands = recorder.Commands;
        Begin(recorder);
        var there = new BufferCopy { Size = raysSent };
        Driver().CmdCopyBuffer(commands, slot.RaysHere.Buffer, slot.RaysThere.Buffer, 1, &there);
        Barrier(
            recorder, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
            PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit);

        Driver().CmdBindPipeline(commands, PipelineBindPoint.Compute, _pipeline);
        DescriptorSet set = slot.Set;
        Driver().CmdBindDescriptorSets(commands, PipelineBindPoint.Compute, _layout, 0, 1, &set, 0, null);
        var values = new Batch(scene.Tree, (uint)count, any ? 1u : 0u, scene.Triangles, number);
        Driver().CmdPushConstants(commands, _layout, ShaderStageFlags.ComputeBit, 0, PushBytes, &values);
        uint firstTime = 2 * (uint)slot.Number;
        if (_times.Handle != 0)
        {
            Driver().CmdResetQueryPool(commands, _times, firstTime, 2);
            Driver().CmdWriteTimestamp(commands, PipelineStageFlags.ComputeShaderBit, _times, firstTime);
        }

        Driver().CmdDispatch(commands, (uint)groups, 1, 1);
        if (_times.Handle != 0)
        {
            Driver().CmdWriteTimestamp(commands, PipelineStageFlags.ComputeShaderBit, _times, firstTime + 1);
        }

        Barrier(
            recorder, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
            PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit);
        var back = new BufferCopy { Size = hitsSent };
        Driver().CmdCopyBuffer(commands, slot.HitsThere.Buffer, slot.HitsHere.Buffer, 1, &back);
        if (ReadsBack)
        {
            new Span<byte>((void*)slot.RaysBack.Host, (int)raysSent).Fill(byte.MaxValue);
            Barrier(
                recorder, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit);
            Driver().CmdCopyBuffer(commands, slot.RaysThere.Buffer, slot.RaysBack.Buffer, 1, &there);
        }

        Barrier(
            recorder, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
        long recorded = Stopwatch.GetTimestamp();
        Run(recorder, after: scene.Built);
        long answered = Stopwatch.GetTimestamp();

        // With a witness the caller gets exactly what was checked, also if more arrives in between.
        var words = new ReadOnlySpan<uint>((void*)slot.HitsHere.Host, (int)hitsSent / sizeof(uint));
        ReadOnlySpan<uint> seen = witness is null ? words : words.ToArray();
        string? finding = witness is null ? null : CardWitness.Check(seen, count, number);
        byte[] returned = ReadsBack ? new Span<byte>((void*)slot.RaysBack.Host, (int)raysSent).ToArray() : [];
        string? changed = ReadsBack && CardWitness.Compare(new ReadOnlySpan<byte>((void*)slot.RaysHere.Host, (int)raysSent), returned) is { } other
            ? "rays: " + other
            : null;
        string name = witness is null ? "" : $"batch {number}, {count} rays, place {slot.Number}, queue {recorder.Queue}";
        if (finding is not null || changed is not null)
        {
            // Before the hits go to the caller: an image that has ended meanwhile takes its memory back, and that throws.
            witness!.Stop();
            try
            {
                slot.IsSuspect = witness.HasStopped;
                string kept = witness.TryKeep(
                    name, new Span<byte>((void*)slot.RaysHere.Host, (int)raysSent).ToArray(), returned, seen.ToArray(), count, any);
                if (finding is not null)
                {
                    witness.WaitForMore();
                    finding += $"; later: {CardWitness.Check(words, count, number) ?? "complete"}";
                }

                witness.Note(name, finding is null ? null : finding + kept, changed is null ? null : changed + kept);
            }
            finally
            {
                witness.Noted();
            }
        }
        else
        {
            witness?.Note(name);
        }

        batch.CopyHitsFrom(MemoryMarshal.Cast<uint, RayHit>(seen)[..count]);

        // If the card was lost before the copy was complete, the copy is worth nothing.
        _failure.ThrowIfFailed();
        if (_settings.Clock is { } clock)
        {
            Interlocked.Add(ref clock.Copying, copied - start + Stopwatch.GetTimestamp() - answered);
            Interlocked.Add(ref clock.Waiting, answered - recorded);
            Interlocked.Add(ref clock.TracingNanoseconds, Nanoseconds(firstTime));
            Interlocked.Increment(ref clock.Batches);
            Interlocked.Add(ref clock.Rays, count);
        }
    }

    private const uint PushBytes = 24;

    // Lets the card copy a number within the main memory. Called by the trial itself, not by a thread of the card.
    private string Ask()
    {
        if (_failure != CardFailure.None)
        {
            return "It had failed before: " + _failure.Message();
        }

        if (_settings.Witness!.HasStopped)
        {
            return "Not asked: the trial has stopped.";
        }

        if (!_slots.TryPop(out Slot? slot))
        {
            return "Not asked: every place is in use.";
        }

        try
        {
            uint number = _settings.Witness!.Next();
            *(uint*)slot.RaysHere.Host = number;
            *(uint*)slot.HitsHere.Host = CardWitness.Nothing;
            Begin(slot.Recorder);
            var one = new BufferCopy { Size = sizeof(uint) };
            Driver().CmdCopyBuffer(slot.Recorder.Commands, slot.RaysHere.Buffer, slot.HitsHere.Buffer, 1, &one);
            Barrier(
                slot.Recorder, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
            Run(slot.Recorder);
            uint found = Volatile.Read(ref *(uint*)slot.HitsHere.Host);
            return found == number ? "It answers." : $"It reports success, but the number has not arrived: {found:X8} instead of {number:X8}.";
        }
        catch (RayTracerException exception)
        {
            return $"{exception.Message} {exception.InnerException?.Message}".TrimEnd();
        }
        finally
        {
            if (!slot.Recorder.IsBusy)
            {
                _slots.Push(slot);
            }
        }
    }

    private long Nanoseconds(uint first)
    {
        if (_times.Handle == 0)
        {
            return 0;
        }

        ulong* times = stackalloc ulong[2];
        Check(Driver().GetQueryPoolResults(_device, _times, first, 2, 2 * sizeof(ulong), times, sizeof(ulong), QueryResultFlags.Result64Bit));
        return (long)(Elapsed(times[0], times[1], _tickBits) * _tick);
    }

    /// <summary>Steps between two readings of a counter that has only some bits and starts again at 0.</summary>
    internal static ulong Elapsed(ulong from, ulong to, uint bits) => (to - from) & (ulong.MaxValue >> (int)(64 - bits));

    private QueryPool CreateTimes()
    {
        var info = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo, QueryType = QueryType.Timestamp, QueryCount = 2 * (uint)_settings.BatchesAtOnce,
        };
        Check(Driver().CreateQueryPool(_device, &info, null, out QueryPool pool));
        _owned.Add(() => Driver().DestroyQueryPool(_device, pool, null));
        return pool;
    }

    private static byte[] ReadShader()
    {
        using Stream stream = typeof(VulkanCard).Assembly.GetManifestResourceStream("rays.comp.spv")!;
        byte[] shader = new byte[stream.Length];
        stream.ReadExactly(shader);
        return shader;
    }

    private (PipelineLayout, Pipeline) CreatePipeline(out DescriptorSetLayout set)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[2];
        for (uint i = 0; i < 2; i++)
        {
            bindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit,
            };
        }

        var setInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings,
        };
        Check(Driver().CreateDescriptorSetLayout(_device, &setInfo, null, out DescriptorSetLayout setLayout));
        _owned.Add(() => Driver().DestroyDescriptorSetLayout(_device, setLayout, null));
        set = setLayout;
        DescriptorSetLayout sets = setLayout;

        var values = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Size = PushBytes };
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &sets,
            PushConstantRangeCount = 1, PPushConstantRanges = &values,
        };
        Check(Driver().CreatePipelineLayout(_device, &layoutInfo, null, out PipelineLayout layout));
        _owned.Add(() => Driver().DestroyPipelineLayout(_device, layout, null));

        // Only the pipeline needs the module.
        using var passing = new Owned(this);
        byte[] shader = ReadShader();
        ShaderModule module;
        fixed (byte* code = shader)
        {
            var moduleInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)shader.Length, PCode = (uint*)code,
            };
            Check(Driver().CreateShaderModule(_device, &moduleInfo, null, out module));
        }

        passing.Add(() => Driver().DestroyShaderModule(_device, module, null));
        fixed (byte* main = "main\0"u8)
        {
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo, Layout = layout,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = main,
                },
            };
            Check(Driver().CreateComputePipelines(_device, default, 1, &info, null, out Pipeline pipeline));
            _owned.Add(() => Driver().DestroyPipeline(_device, pipeline, null));
            return (layout, pipeline);
        }
    }

    private void CreateSlots(DescriptorSetLayout layout)
    {
        uint count = (uint)_settings.BatchesAtOnce;
        var size = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 2 * count };
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, MaxSets = count, PoolSizeCount = 1, PPoolSizes = &size,
        };
        Check(Driver().CreateDescriptorPool(_device, &poolInfo, null, out DescriptorPool pool));
        _owned.Add(() => Driver().DestroyDescriptorPool(_device, pool, null));

        const MemoryPropertyFlags There = MemoryPropertyFlags.DeviceLocalBit;
        const BufferUsageFlags Storage = BufferUsageFlags.StorageBufferBit;
        (ulong rayBytes, ulong hitBytes) = _settings.Witness is null
            ? (BatchRayBytes, BatchHitBytes)
            : (BatchRayBytes + RayBytes, BatchHitBytes + ProofBytes);
        BufferUsageFlags raysUse = Storage | BufferUsageFlags.TransferDstBit | (ReadsBack ? BufferUsageFlags.TransferSrcBit : 0);
        for (int i = 0; i < count; i++)
        {
            Block raysHere = Allocate(_owned, rayBytes, BufferUsageFlags.TransferSrcBit, Here);
            Block hitsHere = Allocate(_owned, hitBytes, BufferUsageFlags.TransferDstBit, Here, Cached);
            Block raysThere = Allocate(_owned, rayBytes, raysUse, There);
            Block hitsThere = Allocate(_owned, hitBytes, Storage | BufferUsageFlags.TransferSrcBit, There);

            DescriptorSetLayout wanted = layout;
            var setInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = pool, DescriptorSetCount = 1, PSetLayouts = &wanted,
            };
            DescriptorSet set;
            Check(Driver().AllocateDescriptorSets(_device, &setInfo, &set));
            Bind(set, 0, raysThere);
            Bind(set, 1, hitsThere);
            _slots.Push(new Slot(i, CreateRecorder(i), raysHere, hitsHere, raysThere, hitsThere, set)
            {
                RaysBack = ReadsBack ? Allocate(_owned, rayBytes, BufferUsageFlags.TransferDstBit, Here, Cached) : default,
            });
        }
    }

    private void Bind(DescriptorSet set, uint binding, Block block)
    {
        var buffer = new DescriptorBufferInfo { Buffer = block.Buffer, Range = Vk.WholeSize };
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = binding, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        Driver().UpdateDescriptorSets(_device, 1, &write, 0, null);
    }
}
