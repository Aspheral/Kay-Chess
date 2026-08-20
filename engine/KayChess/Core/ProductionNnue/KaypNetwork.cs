using System;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace KayChess.Core.ProductionNnue
{
    /// <summary>
    /// Immutable Kay production network file and H128 score head. This model is
    /// deliberately disconnected from the engine's active evaluation and search.
    /// </summary>
    internal sealed class KaypNetwork
    {
        internal const string FeatureSchemaDescriptor =
            "KayChess.HalfKAv2Hm.v1|squares=a1..h8|perspective=W:0,B:56|hmirror=king_file<4?7:0|bucket=(7-rank(ok))*4+7-max(file(ok),7-file(ok))|channel=king?10:piece_type*2+(piece_color==perspective?0:1)|index=bucket*704+channel*64+op|both_kings=active";

        internal const int Version = 1;
        internal const int HeaderBytes = 256;
        internal const int PayloadBytes = 6490400;
        internal const int ChecksumBytes = 32;
        internal const int FileBytes = HeaderBytes + PayloadBytes + ChecksumBytes;
        internal const int HiddenSize = 128;
        internal const int ProductPairs = 64;
        internal const int HeadInputCount = 128;
        internal const int PsqtBucketCount = 8;
        internal const int MaterialBucketCount = 8;
        internal const int ActivationMaximum = 255;
        internal const int ProductShift = 8;
        internal const int ScoreDenominator = 16320;
        internal const int EvaluationClamp = 20000;

        internal const int TransformerBiasOffset = HeaderBytes;
        internal const int TransformerWeightOffset = 512;
        internal const int PsqtWeightOffset = 5767680;
        internal const int HeadBiasOffset = 6488576;
        internal const int HeadWeightOffset = 6488608;
        internal const int ChecksumOffset = 6490656;

        internal const int ManagedLoaderArrayPayloadUpperBound =
            PayloadBytes + HeaderBytes + StreamBufferBytes
            + 2 * ChecksumBytes + 5 * ChecksumBytes;

        private const int StreamBufferBytes = 65536;

        private static readonly byte[] EmptyBytes = new byte[0];
        private static readonly byte[] FeatureSchemaHash =
        {
            0x9b, 0x24, 0x51, 0xa9, 0x63, 0x10, 0x90, 0x28,
            0x02, 0x26, 0x5b, 0xab, 0xa9, 0x4b, 0x6a, 0x72,
            0x4c, 0xbe, 0x3c, 0xfa, 0xc7, 0x31, 0x92, 0x36,
            0xd0, 0x5c, 0x68, 0x41, 0xf5, 0xcc, 0xab, 0xb7
        };

        [ThreadStatic]
        private static byte[] _threadHeadInputs;
        [ThreadStatic]
        private static short[] _threadWidenedHeadInputs;

        private readonly ProductionNnueNetwork _transformer;
        private readonly int[] _psqtWeights;
        private readonly int[] _headBiases;
        private readonly short[] _headWeights;
        private readonly byte[] _campaignConfigurationHash;
        private readonly byte[] _trainingDataManifestHash;
        private readonly byte[] _trainingConfigurationHash;
        private readonly byte[] _sourceCheckpointHash;
        private readonly byte[] _exporterHash;

        private KaypNetwork(
            short[] transformerBiases,
            short[] transformerWeights,
            int[] psqtWeights,
            int[] headBiases,
            short[] headWeights,
            byte[] campaignConfigurationHash,
            byte[] trainingDataManifestHash,
            byte[] trainingConfigurationHash,
            byte[] sourceCheckpointHash,
            byte[] exporterHash)
        {
            _transformer = ProductionNnueNetwork.CreateForValidation(
                transformerBiases, transformerWeights);
            _psqtWeights = psqtWeights;
            _headBiases = headBiases;
            _headWeights = headWeights;
            _campaignConfigurationHash = campaignConfigurationHash;
            _trainingDataManifestHash = trainingDataManifestHash;
            _trainingConfigurationHash = trainingConfigurationHash;
            _sourceCheckpointHash = sourceCheckpointHash;
            _exporterHash = exporterHash;
        }

        internal long TransformerBiasBytes
        {
            get { return (long)HiddenSize * sizeof(short); }
        }

        internal long TransformerWeightBytes
        {
            get { return (long)HalfKAv2Hm.FeatureCount * HiddenSize * sizeof(short); }
        }

        internal long PsqtWeightBytes
        {
            get { return (long)_psqtWeights.Length * sizeof(int); }
        }

        internal long HeadBiasBytes
        {
            get { return (long)_headBiases.Length * sizeof(int); }
        }

        internal long HeadWeightBytes
        {
            get { return (long)_headWeights.Length * sizeof(short); }
        }

        internal long ParameterBytes
        {
            get
            {
                return TransformerBiasBytes + TransformerWeightBytes
                    + PsqtWeightBytes + HeadBiasBytes + HeadWeightBytes;
            }
        }

        internal static byte[] CopyCompiledFeatureSchemaSha256()
        {
            return CopyBytes(FeatureSchemaHash, 0, ChecksumBytes);
        }

        internal byte[] CopyCampaignConfigurationSha256()
        {
            return CopyBytes(_campaignConfigurationHash, 0, ChecksumBytes);
        }

        internal byte[] CopyTrainingDataManifestSha256()
        {
            return CopyBytes(_trainingDataManifestHash, 0, ChecksumBytes);
        }

        internal byte[] CopyTrainingConfigurationSha256()
        {
            return CopyBytes(_trainingConfigurationHash, 0, ChecksumBytes);
        }

        internal byte[] CopySourceCheckpointSha256()
        {
            return CopyBytes(_sourceCheckpointHash, 0, ChecksumBytes);
        }

        internal byte[] CopyExporterSha256()
        {
            return CopyBytes(_exporterHash, 0, ChecksumBytes);
        }

        internal void ReauthenticateProvenance(
            string campaignConfigurationPath,
            string trainingDataManifestPath,
            string trainingConfigurationPath,
            string sourceCheckpointPath,
            string exporterPath)
        {
            RequireArtifactHash(
                campaignConfigurationPath,
                _campaignConfigurationHash,
                "campaign configuration");
            RequireArtifactHash(
                trainingDataManifestPath,
                _trainingDataManifestHash,
                "training data manifest");
            RequireArtifactHash(
                trainingConfigurationPath,
                _trainingConfigurationHash,
                "training configuration");
            RequireArtifactHash(
                sourceCheckpointPath,
                _sourceCheckpointHash,
                "source checkpoint");
            RequireArtifactHash(exporterPath, _exporterHash, "exporter");
        }

        internal static KaypNetwork Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A KAYP path is required", "path");

            using (FileStream stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return Load(stream);
            }
        }

        internal static KaypNetwork Load(Stream stream)
        {
            if (stream == null)
                throw new ArgumentNullException("stream");
            if (!stream.CanRead)
                throw new ArgumentException("The KAYP stream must be readable", "stream");
            if (stream.CanSeek && stream.Length - stream.Position != FileBytes)
                throw new InvalidDataException("KAYP v1 has an invalid fixed file length");

            ValidateCompiledLayout();
            byte[] header = new byte[HeaderBytes];
            ReadExact(stream, header, 0, header.Length,
                "KAYP v1 ended inside its fixed header");
            ValidateHeader(header);

            short[] transformerBiases;
            short[] transformerWeights;
            int[] psqtWeights;
            int[] headBiases;
            short[] headWeights;
            byte[] actualChecksum;
            byte[] transferBuffer = new byte[StreamBufferBytes];
            using (SHA256 hasher = SHA256.Create())
            {
                HashBlock(hasher, header, 0, header.Length);
                transformerBiases = ReadInt16Array(
                    stream, hasher, transferBuffer, HiddenSize);
                transformerWeights = ReadInt16Array(
                    stream,
                    hasher,
                    transferBuffer,
                    checked(HalfKAv2Hm.FeatureCount * HiddenSize));
                psqtWeights = ReadInt32Array(
                    stream,
                    hasher,
                    transferBuffer,
                    checked(HalfKAv2Hm.FeatureCount * PsqtBucketCount));
                headBiases = ReadInt32Array(
                    stream, hasher, transferBuffer, MaterialBucketCount);
                headWeights = ReadInt16Array(
                    stream,
                    hasher,
                    transferBuffer,
                    checked(MaterialBucketCount * HeadInputCount));
                hasher.TransformFinalBlock(EmptyBytes, 0, 0);
                actualChecksum = hasher.Hash;
            }

            byte[] storedChecksum = new byte[ChecksumBytes];
            ReadExact(stream, storedChecksum, 0, storedChecksum.Length,
                "KAYP v1 ended inside its checksum");
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("KAYP v1 contains trailing bytes");
            if (!FixedTimeEquals(actualChecksum, storedChecksum))
                throw new InvalidDataException("KAYP v1 checksum does not match its contents");

            return new KaypNetwork(
                transformerBiases,
                transformerWeights,
                psqtWeights,
                headBiases,
                headWeights,
                CopyBytes(header, 96, ChecksumBytes),
                CopyBytes(header, 128, ChecksumBytes),
                CopyBytes(header, 160, ChecksumBytes),
                CopyBytes(header, 192, ChecksumBytes),
                CopyBytes(header, 224, ChecksumBytes));
        }

        internal static KaypNetwork LoadForValidation(byte[] data)
        {
            if (data == null)
                throw new ArgumentNullException("data");
            using (MemoryStream stream = new MemoryStream(data, false))
                return Load(stream);
        }

        internal static KaypNetwork CreateForValidation(
            short[] transformerBiases,
            short[] transformerWeights,
            int[] psqtWeights,
            int[] headBiases,
            short[] headWeights)
        {
            ValidateValidationArray(
                transformerBiases, HiddenSize, "transformer biases");
            ValidateValidationArray(
                transformerWeights,
                checked(HalfKAv2Hm.FeatureCount * HiddenSize),
                "transformer weights");
            ValidateValidationArray(
                psqtWeights,
                checked(HalfKAv2Hm.FeatureCount * PsqtBucketCount),
                "PSQT weights");
            ValidateValidationArray(
                headBiases, MaterialBucketCount, "head biases");
            ValidateValidationArray(
                headWeights,
                checked(MaterialBucketCount * HeadInputCount),
                "head weights");
            byte[] provenance = new byte[ChecksumBytes];
            provenance[0] = 1;
            return new KaypNetwork(
                transformerBiases,
                transformerWeights,
                psqtWeights,
                headBiases,
                headWeights,
                provenance,
                provenance,
                provenance,
                provenance,
                provenance);
        }

        internal void RefreshAccumulator(
            Position position,
            bool perspectiveWhite,
            short[] accumulator,
            long[] psqtAccumulator,
            ProductionNnueExecutionMode mode)
        {
            int[] featureScratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
            RefreshAccumulator(
                position,
                perspectiveWhite,
                accumulator,
                0,
                psqtAccumulator,
                0,
                featureScratch,
                mode);
        }

        internal void RefreshAccumulator(
            Position position,
            bool perspectiveWhite,
            short[] accumulator,
            int accumulatorOffset,
            long[] psqtAccumulator,
            int psqtOffset,
            int[] featureScratch,
            ProductionNnueExecutionMode mode)
        {
            ValidateTransformerAccumulator(accumulator, accumulatorOffset);
            ValidatePsqtAccumulator(psqtAccumulator, psqtOffset);
            if (featureScratch == null
                || featureScratch.Length < HalfKAv2Hm.MaximumActiveFeatures)
            {
                throw new ArgumentException(
                    "The KAYP feature scratch buffer must hold 32 entries",
                    "featureScratch");
            }

            _transformer.RefreshAccumulator(
                position,
                perspectiveWhite,
                accumulator,
                accumulatorOffset,
                featureScratch,
                mode);
            Array.Clear(psqtAccumulator, psqtOffset, PsqtBucketCount);
            int featureCount = HalfKAv2Hm.EnumerateActiveFeatures(
                position, perspectiveWhite, featureScratch);
            for (int index = 0; index < featureCount; ++index)
            {
                int weightOffset = featureScratch[index] * PsqtBucketCount;
                for (int bucket = 0; bucket < PsqtBucketCount; ++bucket)
                {
                    psqtAccumulator[psqtOffset + bucket] +=
                        _psqtWeights[weightOffset + bucket];
                }
            }
        }

        internal void CopyAccumulatorState(
            short[] sourceAccumulator,
            int sourceAccumulatorOffset,
            long[] sourcePsqt,
            int sourcePsqtOffset,
            short[] destinationAccumulator,
            int destinationAccumulatorOffset,
            long[] destinationPsqt,
            int destinationPsqtOffset)
        {
            ValidateTransformerAccumulator(sourceAccumulator, sourceAccumulatorOffset);
            ValidateTransformerAccumulator(destinationAccumulator, destinationAccumulatorOffset);
            ValidatePsqtAccumulator(sourcePsqt, sourcePsqtOffset);
            ValidatePsqtAccumulator(destinationPsqt, destinationPsqtOffset);
            _transformer.CopyAccumulator(
                sourceAccumulator,
                sourceAccumulatorOffset,
                destinationAccumulator,
                destinationAccumulatorOffset);
            Array.Copy(
                sourcePsqt,
                sourcePsqtOffset,
                destinationPsqt,
                destinationPsqtOffset,
                PsqtBucketCount);
        }

        internal void ApplyFeature(
            short[] accumulator,
            int accumulatorOffset,
            long[] psqtAccumulator,
            int psqtOffset,
            int feature,
            int direction,
            ProductionNnueExecutionMode mode)
        {
            ValidateTransformerAccumulator(accumulator, accumulatorOffset);
            ValidatePsqtAccumulator(psqtAccumulator, psqtOffset);
            if ((uint)feature >= HalfKAv2Hm.FeatureCount)
                throw new ArgumentOutOfRangeException("feature");
            if (direction != 1 && direction != -1)
                throw new ArgumentOutOfRangeException("direction");

            _transformer.ApplyFeature(
                accumulator, accumulatorOffset, feature, direction, mode);
            int weightOffset = feature * PsqtBucketCount;
            if (direction > 0)
            {
                for (int bucket = 0; bucket < PsqtBucketCount; ++bucket)
                {
                    psqtAccumulator[psqtOffset + bucket] +=
                        _psqtWeights[weightOffset + bucket];
                }
            }
            else
            {
                for (int bucket = 0; bucket < PsqtBucketCount; ++bucket)
                {
                    psqtAccumulator[psqtOffset + bucket] -=
                        _psqtWeights[weightOffset + bucket];
                }
            }
        }

        internal int EvaluateAccumulators(
            Position position,
            short[] whiteAccumulator,
            short[] blackAccumulator,
            long[] whitePsqtAccumulator,
            long[] blackPsqtAccumulator,
            ProductionNnueExecutionMode mode)
        {
            EnsureThreadHeadScratch();
            return EvaluateAccumulatorsDetailed(
                position,
                whiteAccumulator,
                0,
                blackAccumulator,
                0,
                whitePsqtAccumulator,
                0,
                blackPsqtAccumulator,
                0,
                mode,
                _threadHeadInputs,
                _threadWidenedHeadInputs).Centipawns;
        }

        internal KaypEvaluationResult EvaluateAccumulatorsDetailed(
            Position position,
            short[] whiteAccumulator,
            int whiteAccumulatorOffset,
            short[] blackAccumulator,
            int blackAccumulatorOffset,
            long[] whitePsqtAccumulator,
            int whitePsqtOffset,
            long[] blackPsqtAccumulator,
            int blackPsqtOffset,
            ProductionNnueExecutionMode mode,
            byte[] headInputs,
            short[] widenedHeadInputs)
        {
            if (position == null)
                throw new ArgumentNullException("position");
            return EvaluateHeadCore(
                whiteAccumulator,
                whiteAccumulatorOffset,
                blackAccumulator,
                blackAccumulatorOffset,
                whitePsqtAccumulator,
                whitePsqtOffset,
                blackPsqtAccumulator,
                blackPsqtOffset,
                position.WhiteToMove,
                Bitboards.PopCount(position.Occupied()),
                _headBiases,
                _headWeights,
                mode,
                headInputs,
                widenedHeadInputs);
        }

        internal static int MaterialBucket(int pieceCount)
        {
            if (pieceCount < 2 || pieceCount > HalfKAv2Hm.MaximumActiveFeatures)
                throw new ArgumentOutOfRangeException("pieceCount");
            return Math.Min(MaterialBucketCount - 1, (pieceCount - 1) / 4);
        }

        internal static int RoundAndClampForValidation(long raw)
        {
            return RoundAndClamp(raw);
        }

        internal static KaypEvaluationResult EvaluateHeadForValidation(
            short[] whiteAccumulator,
            short[] blackAccumulator,
            long[] whitePsqtAccumulator,
            long[] blackPsqtAccumulator,
            bool whiteToMove,
            int pieceCount,
            int[] headBiases,
            short[] headWeights,
            ProductionNnueExecutionMode mode,
            byte[] headInputs,
            short[] widenedHeadInputs)
        {
            if (headBiases == null || headBiases.Length != MaterialBucketCount)
                throw new ArgumentException("KAYP validation requires eight head biases");
            if (headWeights == null
                || headWeights.Length != MaterialBucketCount * HeadInputCount)
            {
                throw new ArgumentException("KAYP validation requires 1024 head weights");
            }
            return EvaluateHeadCore(
                whiteAccumulator,
                0,
                blackAccumulator,
                0,
                whitePsqtAccumulator,
                0,
                blackPsqtAccumulator,
                0,
                whiteToMove,
                pieceCount,
                headBiases,
                headWeights,
                mode,
                headInputs,
                widenedHeadInputs);
        }

        private static KaypEvaluationResult EvaluateHeadCore(
            short[] whiteAccumulator,
            int whiteAccumulatorOffset,
            short[] blackAccumulator,
            int blackAccumulatorOffset,
            long[] whitePsqtAccumulator,
            int whitePsqtOffset,
            long[] blackPsqtAccumulator,
            int blackPsqtOffset,
            bool whiteToMove,
            int pieceCount,
            int[] headBiases,
            short[] headWeights,
            ProductionNnueExecutionMode mode,
            byte[] headInputs,
            short[] widenedHeadInputs)
        {
            ValidateTransformerAccumulator(whiteAccumulator, whiteAccumulatorOffset);
            ValidateTransformerAccumulator(blackAccumulator, blackAccumulatorOffset);
            ValidatePsqtAccumulator(whitePsqtAccumulator, whitePsqtOffset);
            ValidatePsqtAccumulator(blackPsqtAccumulator, blackPsqtOffset);
            if (headInputs == null || headInputs.Length < HeadInputCount)
                throw new ArgumentException("KAYP evaluation requires 128 uint8 inputs");
            if (widenedHeadInputs == null
                || widenedHeadInputs.Length < HeadInputCount)
            {
                throw new ArgumentException("KAYP evaluation requires 128 SIMD inputs");
            }

            int bucket = MaterialBucket(pieceCount);
            short[] usAccumulator = whiteToMove
                ? whiteAccumulator : blackAccumulator;
            int usAccumulatorOffset = whiteToMove
                ? whiteAccumulatorOffset : blackAccumulatorOffset;
            short[] themAccumulator = whiteToMove
                ? blackAccumulator : whiteAccumulator;
            int themAccumulatorOffset = whiteToMove
                ? blackAccumulatorOffset : whiteAccumulatorOffset;
            FillProducts(
                usAccumulator,
                usAccumulatorOffset,
                headInputs,
                widenedHeadInputs,
                0);
            FillProducts(
                themAccumulator,
                themAccumulatorOffset,
                headInputs,
                widenedHeadInputs,
                ProductPairs);
            int weightOffset = bucket * HeadInputCount;
            long rawHead = headBiases[bucket];
            ProductionNnueExecutionMode resolved =
                ProductionNnueNetwork.ResolveExecutionMode(mode);
            if (resolved == ProductionNnueExecutionMode.Vector)
            {
                rawHead += DotVectorStatic(
                    widenedHeadInputs, headWeights, weightOffset);
            }
#if NET8_0_OR_GREATER
            else if (resolved == ProductionNnueExecutionMode.Avx2)
            {
                rawHead += DotAvx2Static(
                    widenedHeadInputs, headWeights, weightOffset);
            }
            else if (resolved == ProductionNnueExecutionMode.Sse2)
            {
                rawHead += DotSse2Static(
                    widenedHeadInputs, headWeights, weightOffset);
            }
#endif
            else
            {
                rawHead += DotScalarStatic(
                    widenedHeadInputs, headWeights, weightOffset, 0);
            }
            long rawPsqt = whiteToMove
                ? whitePsqtAccumulator[whitePsqtOffset + bucket]
                    - blackPsqtAccumulator[blackPsqtOffset + bucket]
                : blackPsqtAccumulator[blackPsqtOffset + bucket]
                    - whitePsqtAccumulator[whitePsqtOffset + bucket];
            long rawScore = rawHead + rawPsqt;
            return new KaypEvaluationResult(
                bucket, rawHead, rawPsqt, rawScore, RoundAndClamp(rawScore));
        }

        private static long DotScalarStatic(
            short[] inputs,
            short[] weights,
            int weightOffset,
            int input)
        {
            long sum = 0;
            for (; input < HeadInputCount; ++input)
                sum += (long)inputs[input] * weights[weightOffset + input];
            return sum;
        }

        private static long DotVectorStatic(
            short[] inputs,
            short[] weights,
            int weightOffset)
        {
            long sum = 0;
            int input = 0;
            int width = Vector<short>.Count;
            int vectorEnd = HeadInputCount - width;
            for (; input <= vectorEnd; input += width)
            {
                Vector<short> values = new Vector<short>(inputs, input);
                Vector<short> vectorWeights = new Vector<short>(
                    weights, weightOffset + input);
                Vector<int> valuesLow;
                Vector<int> valuesHigh;
                Vector<int> weightsLow;
                Vector<int> weightsHigh;
                Vector.Widen(values, out valuesLow, out valuesHigh);
                Vector.Widen(vectorWeights, out weightsLow, out weightsHigh);
                Vector<int> lowProducts = valuesLow * weightsLow;
                Vector<int> highProducts = valuesHigh * weightsHigh;
                for (int lane = 0; lane < Vector<int>.Count; ++lane)
                    sum += (long)lowProducts[lane] + highProducts[lane];
            }
            return sum + DotScalarStatic(inputs, weights, weightOffset, input);
        }

#if NET8_0_OR_GREATER
        private static unsafe long DotSse2Static(
            short[] inputs,
            short[] weights,
            int weightOffset)
        {
            long sum = 0;
            int input = 0;
            int width = Vector128<short>.Count;
            int vectorEnd = HeadInputCount - width;
            fixed (short* inputPointer = inputs)
            fixed (short* weightPointer = weights)
            {
                for (; input <= vectorEnd; input += width)
                {
                    Vector128<int> products = Sse2.MultiplyAddAdjacent(
                        Sse2.LoadVector128(inputPointer + input),
                        Sse2.LoadVector128(weightPointer + weightOffset + input));
                    for (int lane = 0; lane < Vector128<int>.Count; ++lane)
                        sum += products.GetElement(lane);
                }
            }
            return sum + DotScalarStatic(inputs, weights, weightOffset, input);
        }

        private static unsafe long DotAvx2Static(
            short[] inputs,
            short[] weights,
            int weightOffset)
        {
            long sum = 0;
            int input = 0;
            int width = Vector256<short>.Count;
            int vectorEnd = HeadInputCount - width;
            fixed (short* inputPointer = inputs)
            fixed (short* weightPointer = weights)
            {
                for (; input <= vectorEnd; input += width)
                {
                    Vector256<int> products = Avx2.MultiplyAddAdjacent(
                        Avx.LoadVector256(inputPointer + input),
                        Avx.LoadVector256(weightPointer + weightOffset + input));
                    for (int lane = 0; lane < Vector256<int>.Count; ++lane)
                        sum += products.GetElement(lane);
                }
            }
            return sum + DotScalarStatic(inputs, weights, weightOffset, input);
        }
#endif

        private static void EnsureThreadHeadScratch()
        {
            if (_threadHeadInputs == null)
                _threadHeadInputs = new byte[HeadInputCount];
            if (_threadWidenedHeadInputs == null)
                _threadWidenedHeadInputs = new short[HeadInputCount];
        }

        private static void FillProducts(
            short[] accumulator,
            int accumulatorOffset,
            byte[] headInputs,
            short[] widenedHeadInputs,
            int destinationOffset)
        {
            for (int neuron = 0; neuron < ProductPairs; ++neuron)
            {
                int first = ClampActivation(accumulator[accumulatorOffset + neuron]);
                int second = ClampActivation(
                    accumulator[accumulatorOffset + neuron + ProductPairs]);
                byte product = (byte)((first * second) >> ProductShift);
                headInputs[destinationOffset + neuron] = product;
                widenedHeadInputs[destinationOffset + neuron] = product;
            }
        }

        private static int ClampActivation(short value)
        {
            if (value <= 0)
                return 0;
            return value >= ActivationMaximum ? ActivationMaximum : value;
        }

        private static int RoundAndClamp(long raw)
        {
            long rounded = raw / ScoreDenominator;
            long remainder = raw % ScoreDenominator;
            int half = ScoreDenominator / 2;
            if (remainder >= half)
                ++rounded;
            else if (remainder <= -half)
                --rounded;
            if (rounded > EvaluationClamp)
                return EvaluationClamp;
            if (rounded < -EvaluationClamp)
                return -EvaluationClamp;
            return (int)rounded;
        }

        private static void ValidateCompiledLayout()
        {
            int biasBytes = checked(HiddenSize * sizeof(short));
            int transformerBytes = checked(
                HalfKAv2Hm.FeatureCount * HiddenSize * sizeof(short));
            int psqtBytes = checked(
                HalfKAv2Hm.FeatureCount * PsqtBucketCount * sizeof(int));
            int headBiasBytes = checked(MaterialBucketCount * sizeof(int));
            int headWeightBytes = checked(
                MaterialBucketCount * HeadInputCount * sizeof(short));
            if (TransformerBiasOffset != HeaderBytes
                || TransformerWeightOffset != TransformerBiasOffset + biasBytes
                || PsqtWeightOffset != TransformerWeightOffset + transformerBytes
                || HeadBiasOffset != PsqtWeightOffset + psqtBytes
                || HeadWeightOffset != HeadBiasOffset + headBiasBytes
                || ChecksumOffset != HeadWeightOffset + headWeightBytes
                || PayloadBytes != ChecksumOffset - HeaderBytes
                || FileBytes != ChecksumOffset + ChecksumBytes)
            {
                throw new InvalidOperationException("KAYP v1 compiled layout is inconsistent");
            }
        }

        private static void ValidateHeader(byte[] bytes)
        {
            if (bytes[0] != (byte)'K' || bytes[1] != (byte)'A'
                || bytes[2] != (byte)'Y' || bytes[3] != (byte)'P')
            {
                throw new InvalidDataException("KAYP v1 has an invalid magic value");
            }

            RequireUInt16(bytes, 4, Version, "version");
            RequireUInt16(bytes, 6, HeaderBytes, "header length");
            RequireUInt32(bytes, 8, 0x01020304U, "endian tag");
            RequireUInt32(bytes, 12, 1U, "schema version");
            RequireUInt32(bytes, 16, 0U, "flags");
            RequireUInt32(bytes, 20, PayloadBytes, "payload length");
            RequireUInt32(bytes, 24, HalfKAv2Hm.FeatureCount, "feature count");
            RequireUInt16(bytes, 28, HiddenSize, "hidden size");
            RequireUInt16(bytes, 30, ProductPairs, "product pair count");
            RequireByte(bytes, 32, 2, "perspective count");
            RequireByte(bytes, 33, PsqtBucketCount, "PSQT bucket count");
            RequireByte(bytes, 34, MaterialBucketCount, "material bucket count");
            RequireByte(bytes, 35, HalfKAv2Hm.MaximumActiveFeatures, "active feature limit");
            RequireByte(bytes, 36, HalfKAv2Hm.PieceSquareChannels, "piece channel count");
            RequireByte(bytes, 37, HalfKAv2Hm.KingBucketCount, "king bucket count");
            RequireUInt16(bytes, 38, HalfKAv2Hm.PieceSquaresPerBucket, "rows per bucket");
            RequireUInt16(bytes, 40, HeadInputCount, "head input count");
            RequireByte(bytes, 42, 16, "accumulator bit width");
            RequireByte(bytes, 43, 16, "transformer weight bit width");
            RequireByte(bytes, 44, 32, "PSQT weight bit width");
            RequireByte(bytes, 45, 16, "head weight bit width");
            RequireUInt16(bytes, 46, ActivationMaximum, "activation clamp");
            RequireByte(bytes, 48, ProductShift, "product shift");
            RequireByte(bytes, 49, 1, "rounding rule");
            RequireUInt16(bytes, 50, ActivationMaximum, "accumulator scale");
            RequireUInt16(bytes, 52, ProductPairs, "head weight scale");
            RequireUInt16(bytes, 54, ScoreDenominator, "score denominator");
            RequireUInt16(bytes, 56, ScoreDenominator, "PSQT scale");
            RequireUInt16(bytes, 58, EvaluationClamp, "evaluation clamp");
            RequireByte(bytes, 60, 1, "material bucket scheme");
            RequireByte(bytes, 61, 1, "section order");
            RequireUInt16(bytes, 62, 0, "reserved field");

            for (int offset = 64; offset < HeaderBytes; offset += ChecksumBytes)
            {
                if (IsAllZero(bytes, offset, ChecksumBytes))
                    throw new InvalidDataException("KAYP v1 contains an empty provenance hash");
            }
            if (!FixedTimeEquals(bytes, 64, FeatureSchemaHash, 0, ChecksumBytes))
            {
                throw new InvalidDataException(
                    "KAYP v1 uses an incompatible HalfKAv2Hm feature schema");
            }
        }

        private static short[] ReadInt16Array(
            Stream stream,
            HashAlgorithm hasher,
            byte[] transferBuffer,
            int count)
        {
            short[] values = new short[count];
            int value = 0;
            while (value < count)
            {
                int chunkValues = Math.Min(
                    transferBuffer.Length / sizeof(short), count - value);
                int chunkBytes = checked(chunkValues * sizeof(short));
                ReadAndHashExact(stream, hasher, transferBuffer, chunkBytes);
                if (BitConverter.IsLittleEndian)
                {
                    Buffer.BlockCopy(
                        transferBuffer, 0, values, value * sizeof(short), chunkBytes);
                }
                else
                {
                    for (int index = 0; index < chunkValues; ++index)
                    {
                        values[value + index] = unchecked((short)ReadUInt16(
                            transferBuffer, index * sizeof(short)));
                    }
                }
                value += chunkValues;
            }
            return values;
        }

        private static int[] ReadInt32Array(
            Stream stream,
            HashAlgorithm hasher,
            byte[] transferBuffer,
            int count)
        {
            int[] values = new int[count];
            int value = 0;
            while (value < count)
            {
                int chunkValues = Math.Min(
                    transferBuffer.Length / sizeof(int), count - value);
                int chunkBytes = checked(chunkValues * sizeof(int));
                ReadAndHashExact(stream, hasher, transferBuffer, chunkBytes);
                if (BitConverter.IsLittleEndian)
                {
                    Buffer.BlockCopy(
                        transferBuffer, 0, values, value * sizeof(int), chunkBytes);
                }
                else
                {
                    for (int index = 0; index < chunkValues; ++index)
                    {
                        values[value + index] = unchecked((int)ReadUInt32(
                            transferBuffer, index * sizeof(int)));
                    }
                }
                value += chunkValues;
            }
            return values;
        }

        private static void ReadAndHashExact(
            Stream stream,
            HashAlgorithm hasher,
            byte[] buffer,
            int count)
        {
            ReadExact(stream, buffer, 0, count,
                "KAYP v1 ended inside its fixed payload");
            HashBlock(hasher, buffer, 0, count);
        }

        private static void ReadExact(
            Stream stream,
            byte[] buffer,
            int offset,
            int count,
            string error)
        {
            int consumed = 0;
            while (consumed < count)
            {
                int read = stream.Read(buffer, offset + consumed, count - consumed);
                if (read == 0)
                    throw new InvalidDataException(error);
                consumed += read;
            }
        }

        private static void HashBlock(
            HashAlgorithm hasher,
            byte[] buffer,
            int offset,
            int count)
        {
            hasher.TransformBlock(buffer, offset, count, buffer, offset);
        }

        private static void RequireArtifactHash(
            string path,
            byte[] expected,
            string name)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A KAYP " + name + " path is required");
            byte[] actual;
            using (FileStream stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
                actual = sha.ComputeHash(stream);
            if (!FixedTimeEquals(actual, expected))
            {
                throw new InvalidDataException(
                    "KAYP " + name + " provenance does not match its artifact");
            }
        }

        private static byte[] CopyBytes(byte[] source, int offset, int count)
        {
            byte[] copy = new byte[count];
            Buffer.BlockCopy(source, offset, copy, 0, count);
            return copy;
        }

        private static bool IsAllZero(byte[] bytes, int offset, int count)
        {
            byte combined = 0;
            for (int index = 0; index < count; ++index)
                combined |= bytes[offset + index];
            return combined == 0;
        }

        private static bool FixedTimeEquals(byte[] first, byte[] second)
        {
            if (first == null || second == null || first.Length != second.Length)
                return false;
            return FixedTimeEquals(first, 0, second, 0, first.Length);
        }

        private static bool FixedTimeEquals(
            byte[] first,
            int firstOffset,
            byte[] second,
            int secondOffset,
            int count)
        {
            int difference = 0;
            for (int index = 0; index < count; ++index)
                difference |= first[firstOffset + index] ^ second[secondOffset + index];
            return difference == 0;
        }

        private static ushort ReadUInt16(byte[] bytes, int offset)
        {
            return (ushort)(bytes[offset] | (bytes[offset + 1] << 8));
        }

        private static uint ReadUInt32(byte[] bytes, int offset)
        {
            return (uint)(bytes[offset]
                | (bytes[offset + 1] << 8)
                | (bytes[offset + 2] << 16)
                | (bytes[offset + 3] << 24));
        }

        private static void RequireByte(
            byte[] bytes,
            int offset,
            int expected,
            string field)
        {
            if (bytes[offset] != expected)
                throw new InvalidDataException("KAYP v1 has an invalid " + field);
        }

        private static void RequireUInt16(
            byte[] bytes,
            int offset,
            int expected,
            string field)
        {
            if (ReadUInt16(bytes, offset) != expected)
                throw new InvalidDataException("KAYP v1 has an invalid " + field);
        }

        private static void RequireUInt32(
            byte[] bytes,
            int offset,
            uint expected,
            string field)
        {
            if (ReadUInt32(bytes, offset) != expected)
                throw new InvalidDataException("KAYP v1 has an invalid " + field);
        }

        private static void ValidateTransformerAccumulator(
            short[] accumulator,
            int offset)
        {
            if (accumulator == null || offset < 0
                || offset > accumulator.Length - HiddenSize)
            {
                throw new ArgumentException(
                    "A KAYP transformer accumulator must hold 128 values",
                    "accumulator");
            }
        }

        private static void ValidatePsqtAccumulator(long[] accumulator, int offset)
        {
            if (accumulator == null || offset < 0
                || offset > accumulator.Length - PsqtBucketCount)
            {
                throw new ArgumentException(
                    "A KAYP PSQT accumulator must hold eight values",
                    "accumulator");
            }
        }

        private static void ValidateValidationArray(
            Array values,
            int expectedLength,
            string name)
        {
            if (values == null || values.Length != expectedLength)
            {
                throw new ArgumentException(
                    "KAYP validation " + name + " have an invalid fixed length",
                    "values");
            }
        }
    }

    internal struct KaypEvaluationResult
    {
        internal KaypEvaluationResult(
            int materialBucket,
            long rawHead,
            long rawPsqt,
            long rawScore,
            int centipawns)
        {
            MaterialBucket = materialBucket;
            RawHead = rawHead;
            RawPsqt = rawPsqt;
            RawScore = rawScore;
            Centipawns = centipawns;
        }

        internal readonly int MaterialBucket;
        internal readonly long RawHead;
        internal readonly long RawPsqt;
        internal readonly long RawScore;
        internal readonly int Centipawns;
    }
}
