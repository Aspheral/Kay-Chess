using System;
using System.Numerics;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace KayChess.Core.ProductionNnue
{
    internal enum ProductionNnueExecutionMode
    {
        Auto,
        Scalar,
        Vector,
        Sse2,
        Avx2
    }

    /// <summary>
    /// First layer storage and accumulator operations for the future production
    /// network. It intentionally has no score head and is not connected to search.
    /// </summary>
    internal sealed class ProductionNnueNetwork
    {
        internal const int MaximumHiddenSize = 1024;

        private readonly short[] _biases;
        private readonly short[] _featureWeights;

        private ProductionNnueNetwork(short[] biases, short[] featureWeights)
        {
            if (biases == null || biases.Length < 1
                || biases.Length > MaximumHiddenSize)
            {
                throw new ArgumentException(
                    "Production NNUE hidden width must be between 1 and 1024",
                    "biases");
            }
            if (featureWeights == null
                || featureWeights.Length != checked(HalfKAv2Hm.FeatureCount * biases.Length))
            {
                throw new ArgumentException(
                    "Production NNUE weights do not match the feature and hidden dimensions",
                    "featureWeights");
            }

            HiddenSize = biases.Length;
            _biases = biases;
            _featureWeights = featureWeights;
        }

        internal int HiddenSize { get; private set; }

        internal long FeatureWeightBytes
        {
            get { return (long)_featureWeights.Length * sizeof(short); }
        }

        internal long BiasBytes
        {
            get { return (long)_biases.Length * sizeof(short); }
        }

        internal static ProductionNnueNetwork CreateForValidation(
            short[] biases,
            short[] featureWeights)
        {
            return new ProductionNnueNetwork(biases, featureWeights);
        }

        internal static bool IsExecutionModeSupported(ProductionNnueExecutionMode mode)
        {
            if (mode == ProductionNnueExecutionMode.Auto
                || mode == ProductionNnueExecutionMode.Scalar)
            {
                return true;
            }
            if (mode == ProductionNnueExecutionMode.Vector)
                return Vector.IsHardwareAccelerated;
#if NET8_0_OR_GREATER
            if (mode == ProductionNnueExecutionMode.Avx2)
                return Avx2.IsSupported;
            if (mode == ProductionNnueExecutionMode.Sse2)
                return Sse2.IsSupported;
#endif
            return false;
        }

        internal static ProductionNnueExecutionMode ResolveExecutionMode(
            ProductionNnueExecutionMode requested)
        {
            if (requested != ProductionNnueExecutionMode.Auto)
            {
                if (!IsExecutionModeSupported(requested))
                {
                    throw new PlatformNotSupportedException(
                        "The requested production NNUE execution mode is unavailable");
                }
                return requested;
            }
#if NET8_0_OR_GREATER
            if (Avx2.IsSupported)
                return ProductionNnueExecutionMode.Avx2;
            if (Sse2.IsSupported)
                return ProductionNnueExecutionMode.Sse2;
#endif
            return Vector.IsHardwareAccelerated
                ? ProductionNnueExecutionMode.Vector
                : ProductionNnueExecutionMode.Scalar;
        }

        internal void RefreshAccumulator(
            Position position,
            bool perspectiveWhite,
            short[] accumulator,
            int accumulatorOffset,
            int[] featureScratch,
            ProductionNnueExecutionMode mode)
        {
            if (featureScratch == null
                || featureScratch.Length < HalfKAv2Hm.MaximumActiveFeatures)
            {
                throw new ArgumentException(
                    "The production NNUE feature scratch buffer is too small",
                    "featureScratch");
            }
            ValidateAccumulator(accumulator, accumulatorOffset);

            Array.Copy(_biases, 0, accumulator, accumulatorOffset, HiddenSize);
            int featureCount = HalfKAv2Hm.EnumerateActiveFeatures(
                position, perspectiveWhite, featureScratch);
            ProductionNnueExecutionMode resolved = ResolveExecutionMode(mode);
            for (int index = 0; index < featureCount; ++index)
                ApplyFeature(accumulator, accumulatorOffset, featureScratch[index], 1, resolved);
        }

        internal void CopyAccumulator(
            short[] source,
            int sourceOffset,
            short[] destination,
            int destinationOffset)
        {
            ValidateAccumulator(source, sourceOffset);
            ValidateAccumulator(destination, destinationOffset);
            Array.Copy(source, sourceOffset, destination, destinationOffset, HiddenSize);
        }

        internal void ApplyFeature(
            short[] accumulator,
            int accumulatorOffset,
            int feature,
            int direction,
            ProductionNnueExecutionMode mode)
        {
            ValidateAccumulator(accumulator, accumulatorOffset);
            if ((uint)feature >= HalfKAv2Hm.FeatureCount)
                throw new ArgumentOutOfRangeException("feature");
            if (direction != 1 && direction != -1)
                throw new ArgumentOutOfRangeException("direction");

            ProductionNnueExecutionMode resolved = ResolveExecutionMode(mode);
            int weightOffset = feature * HiddenSize;
#if NET8_0_OR_GREATER
            if (resolved == ProductionNnueExecutionMode.Avx2)
            {
                ApplyFeatureAvx2(
                    accumulator, accumulatorOffset, weightOffset, direction);
                return;
            }
            if (resolved == ProductionNnueExecutionMode.Sse2)
            {
                ApplyFeatureSse2(
                    accumulator, accumulatorOffset, weightOffset, direction);
                return;
            }
#endif
            if (resolved == ProductionNnueExecutionMode.Vector)
            {
                ApplyFeatureVector(
                    accumulator, accumulatorOffset, weightOffset, direction);
                return;
            }
            ApplyFeatureScalar(
                accumulator, accumulatorOffset, weightOffset, direction, 0);
        }

        private void ApplyFeatureVector(
            short[] accumulator,
            int accumulatorOffset,
            int weightOffset,
            int direction)
        {
            int neuron = 0;
            int width = Vector<short>.Count;
            int vectorEnd = HiddenSize - width;
            if (direction > 0)
            {
                for (; neuron <= vectorEnd; neuron += width)
                {
                    Vector<short> values = new Vector<short>(
                        accumulator, accumulatorOffset + neuron);
                    Vector<short> weights = new Vector<short>(
                        _featureWeights, weightOffset + neuron);
                    (values + weights).CopyTo(accumulator, accumulatorOffset + neuron);
                }
            }
            else
            {
                for (; neuron <= vectorEnd; neuron += width)
                {
                    Vector<short> values = new Vector<short>(
                        accumulator, accumulatorOffset + neuron);
                    Vector<short> weights = new Vector<short>(
                        _featureWeights, weightOffset + neuron);
                    (values - weights).CopyTo(accumulator, accumulatorOffset + neuron);
                }
            }
            ApplyFeatureScalar(
                accumulator, accumulatorOffset, weightOffset, direction, neuron);
        }

#if NET8_0_OR_GREATER
        private unsafe void ApplyFeatureAvx2(
            short[] accumulator,
            int accumulatorOffset,
            int weightOffset,
            int direction)
        {
            int neuron = 0;
            int width = Vector256<short>.Count;
            int vectorEnd = HiddenSize - width;
            fixed (short* accumulatorPointer = accumulator)
            fixed (short* weightsPointer = _featureWeights)
            {
                for (; neuron <= vectorEnd; neuron += width)
                {
                    Vector256<short> values = Avx.LoadVector256(
                        accumulatorPointer + accumulatorOffset + neuron);
                    Vector256<short> weights = Avx.LoadVector256(
                        weightsPointer + weightOffset + neuron);
                    Vector256<short> result = direction > 0
                        ? Avx2.Add(values, weights)
                        : Avx2.Subtract(values, weights);
                    Avx.Store(accumulatorPointer + accumulatorOffset + neuron, result);
                }
            }
            ApplyFeatureScalar(
                accumulator, accumulatorOffset, weightOffset, direction, neuron);
        }

        private unsafe void ApplyFeatureSse2(
            short[] accumulator,
            int accumulatorOffset,
            int weightOffset,
            int direction)
        {
            int neuron = 0;
            int width = Vector128<short>.Count;
            int vectorEnd = HiddenSize - width;
            fixed (short* accumulatorPointer = accumulator)
            fixed (short* weightsPointer = _featureWeights)
            {
                for (; neuron <= vectorEnd; neuron += width)
                {
                    Vector128<short> values = Sse2.LoadVector128(
                        accumulatorPointer + accumulatorOffset + neuron);
                    Vector128<short> weights = Sse2.LoadVector128(
                        weightsPointer + weightOffset + neuron);
                    Vector128<short> result = direction > 0
                        ? Sse2.Add(values, weights)
                        : Sse2.Subtract(values, weights);
                    Sse2.Store(accumulatorPointer + accumulatorOffset + neuron, result);
                }
            }
            ApplyFeatureScalar(
                accumulator, accumulatorOffset, weightOffset, direction, neuron);
        }
#endif

        private void ApplyFeatureScalar(
            short[] accumulator,
            int accumulatorOffset,
            int weightOffset,
            int direction,
            int neuron)
        {
            if (direction > 0)
            {
                for (; neuron < HiddenSize; ++neuron)
                {
                    accumulator[accumulatorOffset + neuron] = unchecked((short)(
                        accumulator[accumulatorOffset + neuron]
                        + _featureWeights[weightOffset + neuron]));
                }
            }
            else
            {
                for (; neuron < HiddenSize; ++neuron)
                {
                    accumulator[accumulatorOffset + neuron] = unchecked((short)(
                        accumulator[accumulatorOffset + neuron]
                        - _featureWeights[weightOffset + neuron]));
                }
            }
        }

        private void ValidateAccumulator(short[] accumulator, int offset)
        {
            if (accumulator == null || offset < 0
                || offset > accumulator.Length - HiddenSize)
            {
                throw new ArgumentException(
                    "The production NNUE accumulator is too small",
                    "accumulator");
            }
        }
    }
}
