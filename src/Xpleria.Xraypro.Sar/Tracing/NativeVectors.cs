#if !NET10_0_OR_GREATER
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// The vector operations that .NET 8 lacks, with the results that .NET 10 gives on the same processor. On x86 the second
/// value is the result if one of the two is NaN or if both are zeros.
/// </summary>
internal static class NativeVectors
{
    extension(Vector128)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> MaxNative(Vector128<float> left, Vector128<float> right) =>
            Sse.IsSupported ? Sse.Max(left, right)
            : AdvSimd.IsSupported ? AdvSimd.Max(left, right)
            : Vector128.ConditionalSelect(Vector128.GreaterThan(left, right), left, right);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> MinNative(Vector128<float> left, Vector128<float> right) =>
            Sse.IsSupported ? Sse.Min(left, right)
            : AdvSimd.IsSupported ? AdvSimd.Min(left, right)
            : Vector128.ConditionalSelect(Vector128.LessThan(left, right), left, right);

        /// <summary>Every index must be 0 to 3. Vector128.Shuffle is slow in .NET 8 if the indices are not constant.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> ShuffleNative(Vector128<float> vector, Vector128<int> indices) =>
            Avx.IsSupported ? Avx.PermuteVar(vector, indices) : Vector128.Shuffle(vector, indices);
    }
}
#endif
