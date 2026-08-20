using System;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace KayChess.Core
{
    /// <summary>
    /// Quantized HalfKP-style value network. The two perspectives use the
    /// oriented king square plus ten non-king piece channels as sparse inputs.
    /// Networks are optional: Kay keeps the handcrafted evaluator unless a
    /// validated file is explicitly loaded through UCI.
    /// </summary>
    public sealed class NnueNetwork
    {
        public const int HalfKpFeatureCount = 64 * 10 * 64;
        public const int RelationFeatureCount = 12 * 12 * 64;
        public const int FeatureCount = HalfKpFeatureCount + RelationFeatureCount;
        internal const int MaximumRelationKeys = 32 * 31;
        public const int FormatVersion = 3;
        public const int DenseFormatVersion = 2;
        public const int LegacyFormatVersion = 1;
        private const uint FileMagic = 0x4E59414BU; // "KAYN" in little-endian form.
        private const int MaximumHiddenSize = 1024;
        private const int ChecksumLength = 32;

        private readonly int[] _hiddenBias;
        private readonly int[] _featureWeights;
        private readonly int[] _dense1Bias;
        private readonly int[] _dense1Weights;
        private readonly int[] _dense2Bias;
        private readonly int[] _dense2Weights;
        private readonly int[] _outputWeights;
        private readonly int _outputBias;
        private readonly int _relationNeuronCount;

        private NnueNetwork(
            int version,
            int hiddenSize,
            int inputScale,
            int outputScale,
            int scoreScale,
            int denseSize1,
            int denseSize2,
            short[] hiddenBias,
            short[] featureWeights,
            int[] dense1Bias,
            short[] dense1Weights,
            int[] dense2Bias,
            short[] dense2Weights,
            int outputBias,
            short[] outputWeights)
        {
            if (!IsSupportedVersion(version))
                throw new ArgumentOutOfRangeException("version");
            if (hiddenSize < 1 || hiddenSize > MaximumHiddenSize)
                throw new ArgumentOutOfRangeException("hiddenSize");
            if (inputScale < 1 || inputScale > short.MaxValue)
                throw new ArgumentOutOfRangeException("inputScale");
            if (outputScale < 1 || outputScale > short.MaxValue)
                throw new ArgumentOutOfRangeException("outputScale");
            if (scoreScale < 1 || scoreScale > 100000)
                throw new ArgumentOutOfRangeException("scoreScale");
            if (hiddenBias == null || hiddenBias.Length != hiddenSize)
                throw new ArgumentException("NNUE hidden-bias length does not match the hidden size", "hiddenBias");
            if (featureWeights == null
                || featureWeights.Length != checked(FeatureCountForVersion(version) * hiddenSize))
                throw new ArgumentException("NNUE feature-weight length does not match the network dimensions", "featureWeights");
            if (!UsesDenseLayers(version))
            {
                if (denseSize1 != 0 || denseSize2 != 0)
                    throw new ArgumentException("Legacy NNUE networks cannot contain dense hidden layers");
                if (outputWeights == null || outputWeights.Length != checked(hiddenSize * 2))
                    throw new ArgumentException("NNUE output-weight length does not match the hidden size", "outputWeights");
            }
            else
            {
                if (denseSize1 < 1 || denseSize1 > MaximumHiddenSize
                    || denseSize2 < 1 || denseSize2 > MaximumHiddenSize)
                    throw new ArgumentOutOfRangeException("denseSize1");
                if (dense1Bias == null || dense1Bias.Length != denseSize1
                    || dense1Weights == null || dense1Weights.Length != checked(denseSize1 * hiddenSize * 2)
                    || dense2Bias == null || dense2Bias.Length != denseSize2
                    || dense2Weights == null || dense2Weights.Length != checked(denseSize2 * denseSize1)
                    || outputWeights == null || outputWeights.Length != denseSize2)
                    throw new ArgumentException("NNUE dense-layer dimensions do not match the declared sizes");
            }

            Version = version;
            HiddenSize = hiddenSize;
            InputScale = inputScale;
            OutputScale = outputScale;
            ScoreScale = scoreScale;
            DenseSize1 = denseSize1;
            DenseSize2 = denseSize2;
            _hiddenBias = Expand(hiddenBias);
            _featureWeights = Expand(featureWeights);
            _dense1Bias = dense1Bias;
            _dense1Weights = dense1Weights == null ? null : Expand(dense1Weights);
            _dense2Bias = dense2Bias;
            _dense2Weights = dense2Weights == null ? null : Expand(dense2Weights);
            _outputBias = outputBias;
            _outputWeights = Expand(outputWeights);
            _relationNeuronCount = FindRelationNeuronCount();
        }

        public int Version { get; private set; }
        public int HiddenSize { get; private set; }
        public int InputScale { get; private set; }
        public int OutputScale { get; private set; }
        public int ScoreScale { get; private set; }
        public int DenseSize1 { get; private set; }
        public int DenseSize2 { get; private set; }
        internal bool HasRelationFeatures
        {
            get { return UsesRelations(Version) && _relationNeuronCount != 0; }
        }
        internal bool UsesIncrementalRelations
        {
            get { return _relationNeuronCount > 32; }
        }
        public static int AccumulatorVectorWidth
        {
            get { return Vector.IsHardwareAccelerated ? Vector<int>.Count : 1; }
        }

        public static NnueNetwork Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("NNUE path cannot be empty", "path");

            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (BinaryReader reader = new BinaryReader(stream))
            {
                uint magic = reader.ReadUInt32();
                int version = reader.ReadInt32();
                int featureCount = reader.ReadInt32();
                int hiddenSize = reader.ReadInt32();
                int inputScale = reader.ReadInt32();
                int outputScale = reader.ReadInt32();
                int scoreScale = reader.ReadInt32();
                ValidateHeader(magic, version, featureCount, hiddenSize, inputScale, outputScale, scoreScale);

                int denseSize1 = 0;
                int denseSize2 = 0;
                if (UsesDenseLayers(version))
                {
                    denseSize1 = reader.ReadInt32();
                    denseSize2 = reader.ReadInt32();
                    ValidateDenseSizes(denseSize1, denseSize2);
                }

                long expectedLength = ExpectedFileLength(version, hiddenSize, denseSize1, denseSize2);
                if (stream.Length != expectedLength)
                    throw new InvalidDataException("NNUE file length does not match its declared dimensions");
                VerifyChecksum(path, expectedLength);

                short[] hiddenBias = ReadInt16Array(reader, hiddenSize);
                short[] featureWeights = ReadInt16Array(
                    reader, checked(FeatureCountForVersion(version) * hiddenSize));
                int[] dense1Bias = null;
                short[] dense1Weights = null;
                int[] dense2Bias = null;
                short[] dense2Weights = null;
                if (UsesDenseLayers(version))
                {
                    dense1Bias = ReadInt32Array(reader, denseSize1);
                    dense1Weights = ReadInt16Array(reader, checked(denseSize1 * hiddenSize * 2));
                    dense2Bias = ReadInt32Array(reader, denseSize2);
                    dense2Weights = ReadInt16Array(reader, checked(denseSize2 * denseSize1));
                }
                int outputBias = reader.ReadInt32();
                short[] outputWeights = ReadInt16Array(
                    reader, version == LegacyFormatVersion ? checked(hiddenSize * 2) : denseSize2);
                if (stream.Position != stream.Length - ChecksumLength)
                    throw new InvalidDataException("NNUE file contains trailing data");

                return new NnueNetwork(
                    version,
                    hiddenSize,
                    inputScale,
                    outputScale,
                    scoreScale,
                    denseSize1,
                    denseSize2,
                    hiddenBias,
                    featureWeights,
                    dense1Bias,
                    dense1Weights,
                    dense2Bias,
                    dense2Weights,
                    outputBias,
                    outputWeights);
            }
        }

        private int FindRelationNeuronCount()
        {
            if (!UsesRelations(Version))
                return 0;
            for (int neuron = HiddenSize - 1; neuron >= 0; --neuron)
            {
                for (int feature = HalfKpFeatureCount; feature < FeatureCount; ++feature)
                {
                    if (_featureWeights[feature * HiddenSize + neuron] != 0)
                        return neuron + 1;
                }
            }
            return 0;
        }

        internal static NnueNetwork CreateForValidation(
            int hiddenSize,
            int inputScale,
            int outputScale,
            int scoreScale,
            short[] hiddenBias,
            short[] featureWeights,
            int outputBias,
            short[] outputWeights)
        {
            return new NnueNetwork(
                LegacyFormatVersion,
                hiddenSize,
                inputScale,
                outputScale,
                scoreScale,
                0,
                0,
                hiddenBias,
                featureWeights,
                null,
                null,
                null,
                null,
                outputBias,
                outputWeights);
        }

        internal static NnueNetwork CreateV2ForValidation(
            int hiddenSize,
            int inputScale,
            int outputScale,
            int scoreScale,
            int denseSize1,
            int denseSize2,
            short[] hiddenBias,
            short[] featureWeights,
            int[] dense1Bias,
            short[] dense1Weights,
            int[] dense2Bias,
            short[] dense2Weights,
            int outputBias,
            short[] outputWeights)
        {
            return new NnueNetwork(
                DenseFormatVersion, hiddenSize, inputScale, outputScale, scoreScale,
                denseSize1, denseSize2, hiddenBias, featureWeights,
                dense1Bias, dense1Weights, dense2Bias, dense2Weights,
                outputBias, outputWeights);
        }

        internal static NnueNetwork CreateV3ForValidation(
            int hiddenSize,
            int inputScale,
            int outputScale,
            int scoreScale,
            int denseSize1,
            int denseSize2,
            short[] hiddenBias,
            short[] featureWeights,
            int[] dense1Bias,
            short[] dense1Weights,
            int[] dense2Bias,
            short[] dense2Weights,
            int outputBias,
            short[] outputWeights)
        {
            return new NnueNetwork(
                FormatVersion, hiddenSize, inputScale, outputScale, scoreScale,
                denseSize1, denseSize2, hiddenBias, featureWeights,
                dense1Bias, dense1Weights, dense2Bias, dense2Weights,
                outputBias, outputWeights);
        }

        internal void SaveForValidation(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write(FileMagic);
                writer.Write(Version);
                writer.Write(FeatureCountForVersion(Version));
                writer.Write(HiddenSize);
                writer.Write(InputScale);
                writer.Write(OutputScale);
                writer.Write(ScoreScale);
                if (UsesDenseLayers(Version))
                {
                    writer.Write(DenseSize1);
                    writer.Write(DenseSize2);
                }
                WriteInt16Array(writer, _hiddenBias);
                WriteInt16Array(writer, _featureWeights);
                if (UsesDenseLayers(Version))
                {
                    WriteInt32Array(writer, _dense1Bias);
                    WriteInt16Array(writer, _dense1Weights);
                    WriteInt32Array(writer, _dense2Bias);
                    WriteInt16Array(writer, _dense2Weights);
                }
                writer.Write(_outputBias);
                WriteInt16Array(writer, _outputWeights);
            }
            AppendChecksum(path);
        }

        internal int Evaluate(Position position, int[] whiteAccumulator, int[] blackAccumulator)
        {
            int[] denseInput = UsesDenseLayers(Version) ? new int[HiddenSize * 2] : null;
            int[] dense1 = UsesDenseLayers(Version) ? new int[DenseSize1] : null;
            int[] dense2 = UsesDenseLayers(Version) ? new int[DenseSize2] : null;
            return Evaluate(position, whiteAccumulator, blackAccumulator, denseInput, dense1, dense2);
        }

        internal int Evaluate(
            Position position,
            int[] whiteAccumulator,
            int[] blackAccumulator,
            int[] denseInput,
            int[] dense1,
            int[] dense2)
        {
            if (position == null) throw new ArgumentNullException("position");
            if (whiteAccumulator == null || whiteAccumulator.Length < HiddenSize)
                throw new ArgumentException("White NNUE accumulator is too small", "whiteAccumulator");
            if (blackAccumulator == null || blackAccumulator.Length < HiddenSize)
                throw new ArgumentException("Black NNUE accumulator is too small", "blackAccumulator");

            RefreshAccumulator(position, true, whiteAccumulator);
            RefreshAccumulator(position, false, blackAccumulator);
            return EvaluateAccumulators(
                position, position.WhiteToMove, whiteAccumulator, blackAccumulator,
                denseInput, dense1, dense2);
        }

        internal int EvaluateAccumulators(
            Position position,
            bool whiteToMove,
            int[] whiteAccumulator,
            int[] blackAccumulator)
        {
            int[] denseInput = UsesDenseLayers(Version) ? new int[HiddenSize * 2] : null;
            int[] dense1 = UsesDenseLayers(Version) ? new int[DenseSize1] : null;
            int[] dense2 = UsesDenseLayers(Version) ? new int[DenseSize2] : null;
            return EvaluateAccumulators(
                position, whiteToMove, whiteAccumulator, blackAccumulator,
                denseInput, dense1, dense2);
        }

        internal int EvaluateAccumulators(
            Position position,
            bool whiteToMove,
            int[] whiteAccumulator,
            int[] blackAccumulator,
            int[] denseInput,
            int[] dense1,
            int[] dense2)
        {
            if (whiteAccumulator == null || whiteAccumulator.Length < HiddenSize
                || blackAccumulator == null || blackAccumulator.Length < HiddenSize)
            {
                throw new ArgumentException("NNUE accumulator is too small");
            }
            if (position == null)
                throw new ArgumentNullException("position");
            int[] us = whiteToMove ? whiteAccumulator : blackAccumulator;
            int[] them = whiteToMove ? blackAccumulator : whiteAccumulator;
            if (UsesDenseLayers(Version))
                return EvaluateDense(
                    position, whiteToMove, us, them, null, null,
                    denseInput, dense1, dense2);

            long sum = _outputBias;
            for (int neuron = 0; neuron < HiddenSize; ++neuron)
            {
                int usValue = ClampActivation(us[neuron]);
                int themValue = ClampActivation(them[neuron]);
                sum += (long)usValue * _outputWeights[neuron];
                sum += (long)themValue * _outputWeights[HiddenSize + neuron];
            }

            long denominator = (long)InputScale * OutputScale;
            long centipawns = sum * ScoreScale / denominator;
            if (centipawns > 10000L) return 10000;
            if (centipawns < -10000L) return -10000;
            return (int)centipawns;
        }

        internal int EvaluateAccumulators(
            bool whiteToMove,
            int[] whiteAccumulator,
            int[] blackAccumulator,
            int[] whiteRelationAccumulator,
            int[] blackRelationAccumulator,
            int[] denseInput,
            int[] dense1,
            int[] dense2)
        {
            if (!UsesRelations(Version))
                throw new InvalidOperationException(
                    "Separate relation accumulators require an NNUE v3 network");
            if (whiteAccumulator == null || whiteAccumulator.Length < HiddenSize
                || blackAccumulator == null || blackAccumulator.Length < HiddenSize
                || whiteRelationAccumulator == null
                || whiteRelationAccumulator.Length < HiddenSize
                || blackRelationAccumulator == null
                || blackRelationAccumulator.Length < HiddenSize)
            {
                throw new ArgumentException("NNUE accumulator is too small");
            }

            int[] us = whiteToMove ? whiteAccumulator : blackAccumulator;
            int[] them = whiteToMove ? blackAccumulator : whiteAccumulator;
            int[] usRelations = whiteToMove
                ? whiteRelationAccumulator : blackRelationAccumulator;
            int[] themRelations = whiteToMove
                ? blackRelationAccumulator : whiteRelationAccumulator;
            return EvaluateDense(
                null, whiteToMove, us, them, usRelations, themRelations,
                denseInput, dense1, dense2);
        }

        private int EvaluateDense(
            Position position,
            bool whiteToMove,
            int[] us,
            int[] them,
            int[] usRelations,
            int[] themRelations,
            int[] denseInput,
            int[] dense1,
            int[] dense2)
        {
            int inputWidth = HiddenSize * 2;
            if (denseInput == null || denseInput.Length < inputWidth
                || dense1 == null || dense1.Length < DenseSize1
                || dense2 == null || dense2.Length < DenseSize2)
                throw new ArgumentException("NNUE dense scratch buffer is too small");

            if (UsesRelations(Version))
            {
                if (usRelations != null && themRelations != null)
                {
                    for (int neuron = 0; neuron < HiddenSize; ++neuron)
                    {
                        denseInput[neuron] = us[neuron] + usRelations[neuron];
                        denseInput[HiddenSize + neuron] =
                            them[neuron] + themRelations[neuron];
                    }
                }
                else
                {
                    if (position == null)
                        throw new ArgumentNullException("position");
                    Array.Copy(us, 0, denseInput, 0, HiddenSize);
                    Array.Copy(them, 0, denseInput, HiddenSize, HiddenSize);
                    ApplyRelations(position, whiteToMove, denseInput);
                }
                for (int neuron = 0; neuron < inputWidth; ++neuron)
                    denseInput[neuron] = ClampActivation(denseInput[neuron]);
            }
            else
            {
                for (int neuron = 0; neuron < HiddenSize; ++neuron)
                {
                    denseInput[neuron] = ClampActivation(us[neuron]);
                    denseInput[HiddenSize + neuron] = ClampActivation(them[neuron]);
                }
            }
            for (int output = 0; output < DenseSize1; ++output)
            {
                int offset = output * inputWidth;
                long sum = DenseDot(denseInput, inputWidth, _dense1Weights, offset)
                    + _dense1Bias[output];
                dense1[output] = ClampDenseActivation(sum / OutputScale);
            }

            for (int output = 0; output < DenseSize2; ++output)
            {
                int offset = output * DenseSize1;
                long sum = DenseDot(dense1, DenseSize1, _dense2Weights, offset)
                    + _dense2Bias[output];
                dense2[output] = ClampDenseActivation(sum / OutputScale);
            }

            long finalSum = DenseDot(dense2, DenseSize2, _outputWeights, 0) + _outputBias;
            long denominator = (long)InputScale * OutputScale;
            long centipawns = finalSum * ScoreScale / denominator;
            if (centipawns > 10000L) return 10000;
            if (centipawns < -10000L) return -10000;
            return (int)centipawns;
        }

        private long DenseDot(int[] inputs, int count, int[] weights, int weightOffset)
        {
            long sum = 0L;
            int index = 0;
            if (Vector.IsHardwareAccelerated
                && (long)InputScale * short.MaxValue * Vector<int>.Count <= int.MaxValue)
            {
                int width = Vector<int>.Count;
                int vectorEnd = count - width;
                for (; index <= vectorEnd; index += width)
                {
                    Vector<int> inputValues = new Vector<int>(inputs, index);
                    Vector<int> weightValues = new Vector<int>(weights, weightOffset + index);
                    sum += Vector.Dot(inputValues, weightValues);
                }
            }
            for (; index < count; ++index)
                sum += (long)inputs[index] * weights[weightOffset + index];
            return sum;
        }

        private int ClampDenseActivation(long value)
        {
            if (value <= 0L) return 0;
            return value >= InputScale ? InputScale : (int)value;
        }

        internal static int FeatureIndex(bool perspectiveWhite, int kingSquare, Piece piece, int pieceSquare)
        {
            int type = Pieces.TypeOf(piece);
            if (piece == Piece.None || type == 5)
                throw new ArgumentException("HalfKP features contain non-king pieces only", "piece");
            int orientedKing = perspectiveWhite ? kingSquare : kingSquare ^ 56;
            int orientedPiece = perspectiveWhite ? pieceSquare : pieceSquare ^ 56;
            bool friendly = Pieces.IsWhite(piece) == perspectiveWhite;
            int channel = type + (friendly ? 0 : 5);
            return (orientedKing * 10 + channel) * 64 + orientedPiece;
        }

        internal static int RelationFeatureIndex(
            bool perspectiveWhite, Piece attacker, Piece target, int targetSquare)
        {
            if (attacker == Piece.None)
                throw new ArgumentException("NNUE relations require an attacker", "attacker");
            if (target == Piece.None)
                throw new ArgumentException("NNUE relations require an occupied target", "target");
            if ((uint)targetSquare >= 64U)
                throw new ArgumentOutOfRangeException("targetSquare");

            int orientedTarget = perspectiveWhite ? targetSquare : targetSquare ^ 56;
            int attackerChannel = Pieces.TypeOf(attacker)
                + (Pieces.IsWhite(attacker) == perspectiveWhite ? 0 : 6);
            int targetChannel = Pieces.TypeOf(target)
                + (Pieces.IsWhite(target) == perspectiveWhite ? 0 : 6);
            return HalfKpFeatureCount
                + (attackerChannel * 12 + targetChannel) * 64
                + orientedTarget;
        }

        private void ApplyRelations(Position position, bool usWhite, int[] denseInput)
        {
            if (_relationNeuronCount == 0)
                return;
            ulong occupied = position.Occupied();
            for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
            {
                Piece attacker = (Piece)pieceIndex;
                ulong attackers = position.PieceBitboard(attacker);
                while (attackers != 0UL)
                {
                    int attackerSquare = Bitboards.PopLeastSignificantBit(ref attackers);
                    ulong targets = AttacksFrom(attacker, attackerSquare, occupied) & occupied;
                    while (targets != 0UL)
                    {
                        int targetSquare = Bitboards.PopLeastSignificantBit(ref targets);
                        Piece target = position.PieceAt(targetSquare);
                        int usFeature = RelationFeatureIndex(
                            usWhite, attacker, target, targetSquare);
                        int themFeature = RelationFeatureIndex(
                            !usWhite, attacker, target, targetSquare);
                        ApplyRelationWeightRow(denseInput, 0, usFeature, 1);
                        ApplyRelationWeightRow(denseInput, HiddenSize, themFeature, 1);
                    }
                }
            }
        }

        internal void RefreshRelationAccumulators(
            Position position,
            int[] whiteAccumulator,
            int[] blackAccumulator,
            int[] relationKeys)
        {
            if (position == null) throw new ArgumentNullException("position");
            ValidateRelationBuffers(
                whiteAccumulator, blackAccumulator, relationKeys, relationKeys);
            Array.Clear(whiteAccumulator, 0, HiddenSize);
            Array.Clear(blackAccumulator, 0, HiddenSize);
            if (!UsesRelations(Version) || _relationNeuronCount == 0)
                return;

            int count = EnumerateRelationKeys(position, relationKeys);
            for (int index = 0; index < count; ++index)
                ApplyRelationKeyPair(
                    whiteAccumulator, blackAccumulator, relationKeys[index], 1);
        }

        internal void UpdateRelationAccumulatorsAfterMove(
            Position childPosition,
            UndoState undo,
            int[] parentWhiteAccumulator,
            int[] parentBlackAccumulator,
            int[] childWhiteAccumulator,
            int[] childBlackAccumulator,
            int[] beforeKeys,
            int[] afterKeys,
            ulong[] beforePieceBoards)
        {
            if (childPosition == null) throw new ArgumentNullException("childPosition");
            ValidateRelationBuffers(
                parentWhiteAccumulator, parentBlackAccumulator, beforeKeys, afterKeys);
            if (beforePieceBoards == null || beforePieceBoards.Length < 12)
                throw new ArgumentException("NNUE before-move piece scratch is too small");
            if (childWhiteAccumulator == null || childWhiteAccumulator.Length < HiddenSize
                || childBlackAccumulator == null || childBlackAccumulator.Length < HiddenSize)
            {
                throw new ArgumentException("NNUE relation accumulator is too small");
            }

            Array.Copy(parentWhiteAccumulator, childWhiteAccumulator, HiddenSize);
            Array.Copy(parentBlackAccumulator, childBlackAccumulator, HiddenSize);
            if (!UsesRelations(Version) || _relationNeuronCount == 0)
                return;

            ulong changedSquares = ChangedSquares(undo);
            BuildPieceBoardsBeforeMove(childPosition, undo, beforePieceBoards);
            int beforeCount = EnumerateAffectedRelationKeysBeforeMove(
                childPosition, undo, changedSquares, beforePieceBoards, beforeKeys);
            int afterCount = EnumerateAffectedRelationKeys(
                childPosition, changedSquares, afterKeys);
            SortRelationKeys(beforeKeys, beforeCount);
            SortRelationKeys(afterKeys, afterCount);

            int beforeIndex = 0;
            int afterIndex = 0;
            while (beforeIndex < beforeCount || afterIndex < afterCount)
            {
                if (afterIndex >= afterCount
                    || (beforeIndex < beforeCount
                        && beforeKeys[beforeIndex] < afterKeys[afterIndex]))
                {
                    ApplyRelationKeyPair(
                        childWhiteAccumulator,
                        childBlackAccumulator,
                        beforeKeys[beforeIndex++],
                        -1);
                }
                else if (beforeIndex >= beforeCount
                    || afterKeys[afterIndex] < beforeKeys[beforeIndex])
                {
                    ApplyRelationKeyPair(
                        childWhiteAccumulator,
                        childBlackAccumulator,
                        afterKeys[afterIndex++],
                        1);
                }
                else
                {
                    ++beforeIndex;
                    ++afterIndex;
                }
            }
        }

        private void ValidateRelationBuffers(
            int[] whiteAccumulator,
            int[] blackAccumulator,
            int[] beforeKeys,
            int[] afterKeys)
        {
            if (whiteAccumulator == null || whiteAccumulator.Length < HiddenSize
                || blackAccumulator == null || blackAccumulator.Length < HiddenSize)
            {
                throw new ArgumentException("NNUE relation accumulator is too small");
            }
            if (beforeKeys == null || beforeKeys.Length < MaximumRelationKeys
                || afterKeys == null || afterKeys.Length < MaximumRelationKeys)
            {
                throw new ArgumentException("NNUE relation-key scratch buffer is too small");
            }
        }

        private void ApplyRelationKeyPair(
            int[] whiteAccumulator,
            int[] blackAccumulator,
            int rawKey,
            int direction)
        {
            int targetSquare = rawKey & 63;
            int pair = rawKey >> 6;
            Piece target = (Piece)(pair % 12);
            Piece attacker = (Piece)(pair / 12);
            ApplyRelationWeightRow(
                whiteAccumulator,
                0,
                RelationFeatureIndex(true, attacker, target, targetSquare),
                direction);
            ApplyRelationWeightRow(
                blackAccumulator,
                0,
                RelationFeatureIndex(false, attacker, target, targetSquare),
                direction);
        }

        private static int EnumerateRelationKeys(Position position, int[] keys)
        {
            ulong occupied = position.Occupied();
            int count = 0;
            for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
            {
                Piece attacker = (Piece)pieceIndex;
                ulong attackers = position.PieceBitboard(attacker);
                while (attackers != 0UL)
                {
                    int attackerSquare = Bitboards.PopLeastSignificantBit(ref attackers);
                    ulong targets = AttacksFrom(attacker, attackerSquare, occupied) & occupied;
                    while (targets != 0UL)
                    {
                        int targetSquare = Bitboards.PopLeastSignificantBit(ref targets);
                        Piece target = position.PieceAt(targetSquare);
                        keys[count++] = RawRelationKey(attacker, target, targetSquare);
                    }
                }
            }
            return count;
        }

        private static int EnumerateAffectedRelationKeys(
            Position position,
            ulong changedSquares,
            int[] keys)
        {
            ulong occupied = position.Occupied();
            ulong affectedAttackers = changedSquares & occupied;
            ulong changed = changedSquares;
            while (changed != 0UL)
            {
                int changedSquare = Bitboards.PopLeastSignificantBit(ref changed);
                affectedAttackers |= AttackersToSquare(
                    position, changedSquare, occupied);
            }
            int count = 0;
            while (affectedAttackers != 0UL)
            {
                int attackerSquare = Bitboards.PopLeastSignificantBit(ref affectedAttackers);
                Piece attacker = position.PieceAt(attackerSquare);
                ulong targets = AttacksFrom(attacker, attackerSquare, occupied) & occupied;
                while (targets != 0UL)
                {
                    int targetSquare = Bitboards.PopLeastSignificantBit(ref targets);
                    Piece target = position.PieceAt(targetSquare);
                    keys[count++] = RawRelationKey(attacker, target, targetSquare);
                }
            }
            return count;
        }

        private static int EnumerateAffectedRelationKeysBeforeMove(
            Position childPosition,
            UndoState undo,
            ulong changedSquares,
            ulong[] pieceBoards,
            int[] keys)
        {
            ulong occupied = OccupiedBeforeMove(childPosition, undo);
            ulong affectedAttackers = changedSquares & occupied;
            ulong changed = changedSquares;
            while (changed != 0UL)
            {
                int changedSquare = Bitboards.PopLeastSignificantBit(ref changed);
                affectedAttackers |= AttackersToSquare(
                    pieceBoards, changedSquare, occupied);
            }
            int count = 0;
            while (affectedAttackers != 0UL)
            {
                int attackerSquare = Bitboards.PopLeastSignificantBit(ref affectedAttackers);
                Piece attacker = PieceAtBeforeMove(childPosition, undo, attackerSquare);
                ulong targets = AttacksFrom(attacker, attackerSquare, occupied) & occupied;
                while (targets != 0UL)
                {
                    int targetSquare = Bitboards.PopLeastSignificantBit(ref targets);
                    Piece target = PieceAtBeforeMove(childPosition, undo, targetSquare);
                    keys[count++] = RawRelationKey(attacker, target, targetSquare);
                }
            }
            return count;
        }

        private static ulong AttackersToSquare(
            Position position,
            int square,
            ulong occupied)
        {
            ulong pawns = (Bitboards.PawnAttacks[1, square]
                    & position.PieceBitboard(Piece.WhitePawn))
                | (Bitboards.PawnAttacks[0, square]
                    & position.PieceBitboard(Piece.BlackPawn));
            ulong knights = Bitboards.KnightAttacks[square]
                & (position.PieceBitboard(Piece.WhiteKnight)
                    | position.PieceBitboard(Piece.BlackKnight));
            ulong bishopsAndQueens = position.PieceBitboard(Piece.WhiteBishop)
                | position.PieceBitboard(Piece.BlackBishop)
                | position.PieceBitboard(Piece.WhiteQueen)
                | position.PieceBitboard(Piece.BlackQueen);
            ulong rooksAndQueens = position.PieceBitboard(Piece.WhiteRook)
                | position.PieceBitboard(Piece.BlackRook)
                | position.PieceBitboard(Piece.WhiteQueen)
                | position.PieceBitboard(Piece.BlackQueen);
            ulong kings = position.PieceBitboard(Piece.WhiteKing)
                | position.PieceBitboard(Piece.BlackKing);
            return pawns
                | knights
                | (Bitboards.BishopAttacks(square, occupied) & bishopsAndQueens)
                | (Bitboards.RookAttacks(square, occupied) & rooksAndQueens)
                | (Bitboards.KingAttacks[square] & kings);
        }

        private static ulong AttackersToSquare(
            ulong[] pieceBoards,
            int square,
            ulong occupied)
        {
            ulong pawns = (Bitboards.PawnAttacks[1, square]
                    & pieceBoards[(int)Piece.WhitePawn])
                | (Bitboards.PawnAttacks[0, square]
                    & pieceBoards[(int)Piece.BlackPawn]);
            ulong knights = Bitboards.KnightAttacks[square]
                & (pieceBoards[(int)Piece.WhiteKnight]
                    | pieceBoards[(int)Piece.BlackKnight]);
            ulong bishopsAndQueens = pieceBoards[(int)Piece.WhiteBishop]
                | pieceBoards[(int)Piece.BlackBishop]
                | pieceBoards[(int)Piece.WhiteQueen]
                | pieceBoards[(int)Piece.BlackQueen];
            ulong rooksAndQueens = pieceBoards[(int)Piece.WhiteRook]
                | pieceBoards[(int)Piece.BlackRook]
                | pieceBoards[(int)Piece.WhiteQueen]
                | pieceBoards[(int)Piece.BlackQueen];
            ulong kings = pieceBoards[(int)Piece.WhiteKing]
                | pieceBoards[(int)Piece.BlackKing];
            return pawns
                | knights
                | (Bitboards.BishopAttacks(square, occupied) & bishopsAndQueens)
                | (Bitboards.RookAttacks(square, occupied) & rooksAndQueens)
                | (Bitboards.KingAttacks[square] & kings);
        }

        private static void BuildPieceBoardsBeforeMove(
            Position childPosition,
            UndoState undo,
            ulong[] pieceBoards)
        {
            for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
                pieceBoards[pieceIndex] = childPosition.PieceBitboard((Piece)pieceIndex);

            Move move = undo.Move;
            Piece destinationPiece = childPosition.PieceAt(move.To);
            pieceBoards[(int)destinationPiece] &= ~Board.Bit(move.To);
            pieceBoards[(int)undo.MovingPiece] |= Board.Bit(move.From);
            if (undo.CapturedPiece != Piece.None)
                pieceBoards[(int)undo.CapturedPiece] |= Board.Bit(undo.CapturedSquare);

            int rookFrom;
            int rookTo;
            if (TryGetCastlingRookSquares(move, out rookFrom, out rookTo))
            {
                Piece rook = Pieces.IsWhite(undo.MovingPiece)
                    ? Piece.WhiteRook : Piece.BlackRook;
                pieceBoards[(int)rook] &= ~Board.Bit(rookTo);
                pieceBoards[(int)rook] |= Board.Bit(rookFrom);
            }
        }

        private static ulong ChangedSquares(UndoState undo)
        {
            Move move = undo.Move;
            ulong changed = Board.Bit(move.From) | Board.Bit(move.To);
            if (undo.CapturedPiece != Piece.None)
                changed |= Board.Bit(undo.CapturedSquare);
            int rookFrom;
            int rookTo;
            if (TryGetCastlingRookSquares(move, out rookFrom, out rookTo))
                changed |= Board.Bit(rookFrom) | Board.Bit(rookTo);
            return changed;
        }

        private static void SortRelationKeys(int[] keys, int count)
        {
            for (int index = 1; index < count; ++index)
            {
                int value = keys[index];
                int destination = index;
                while (destination > 0 && value < keys[destination - 1])
                {
                    keys[destination] = keys[destination - 1];
                    --destination;
                }
                keys[destination] = value;
            }
        }

        private static int RawRelationKey(Piece attacker, Piece target, int targetSquare)
        {
            return (((int)attacker * 12 + (int)target) * 64) + targetSquare;
        }

        private static ulong OccupiedBeforeMove(Position childPosition, UndoState undo)
        {
            Move move = undo.Move;
            ulong occupied = childPosition.Occupied();
            occupied &= ~Board.Bit(move.To);
            occupied |= Board.Bit(move.From);
            if (undo.CapturedPiece != Piece.None)
                occupied |= Board.Bit(undo.CapturedSquare);

            int rookFrom;
            int rookTo;
            if (TryGetCastlingRookSquares(move, out rookFrom, out rookTo))
            {
                occupied &= ~Board.Bit(rookTo);
                occupied |= Board.Bit(rookFrom);
            }
            return occupied;
        }

        private static Piece PieceAtBeforeMove(
            Position childPosition,
            UndoState undo,
            int square)
        {
            Move move = undo.Move;
            if (square == move.From)
                return undo.MovingPiece;
            if (square == move.To)
            {
                return undo.CapturedPiece != Piece.None
                        && undo.CapturedSquare == move.To
                    ? undo.CapturedPiece
                    : Piece.None;
            }
            if (undo.CapturedPiece != Piece.None && square == undo.CapturedSquare)
                return undo.CapturedPiece;

            int rookFrom;
            int rookTo;
            if (TryGetCastlingRookSquares(move, out rookFrom, out rookTo))
            {
                if (square == rookFrom)
                    return Pieces.IsWhite(undo.MovingPiece)
                        ? Piece.WhiteRook : Piece.BlackRook;
                if (square == rookTo)
                    return Piece.None;
            }
            return childPosition.PieceAt(square);
        }

        private static bool TryGetCastlingRookSquares(
            Move move,
            out int rookFrom,
            out int rookTo)
        {
            rookFrom = -1;
            rookTo = -1;
            if ((move.Flags & MoveFlags.Castle) == 0)
                return false;
            if (move.To == 6) { rookFrom = 7; rookTo = 5; }
            else if (move.To == 2) { rookFrom = 0; rookTo = 3; }
            else if (move.To == 62) { rookFrom = 63; rookTo = 61; }
            else if (move.To == 58) { rookFrom = 56; rookTo = 59; }
            else throw new InvalidOperationException("Invalid castling destination");
            return true;
        }

        private static ulong AttacksFrom(Piece attacker, int square, ulong occupied)
        {
            switch (Pieces.TypeOf(attacker))
            {
                case 0:
                    return Bitboards.PawnAttacks[Pieces.IsWhite(attacker) ? 0 : 1, square];
                case 1:
                    return Bitboards.KnightAttacks[square];
                case 2:
                    return Bitboards.BishopAttacks(square, occupied);
                case 3:
                    return Bitboards.RookAttacks(square, occupied);
                case 4:
                    return Bitboards.QueenAttacks(square, occupied);
                default:
                    return Bitboards.KingAttacks[square];
            }
        }

        internal void RefreshAccumulator(Position position, bool perspectiveWhite, int[] accumulator)
        {
            Array.Copy(_hiddenBias, accumulator, HiddenSize);

            Piece king = perspectiveWhite ? Piece.WhiteKing : Piece.BlackKing;
            ulong kingBoard = position.PieceBitboard(king);
            if (kingBoard == 0UL)
                throw new InvalidOperationException("NNUE evaluation requires both kings");
            int kingSquare = Bitboards.LeastSignificantBit(kingBoard);

            for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
            {
                Piece piece = (Piece)pieceIndex;
                if (Pieces.TypeOf(piece) == 5)
                    continue;
                ulong pieces = position.PieceBitboard(piece);
                while (pieces != 0UL)
                {
                    int square = Bitboards.PopLeastSignificantBit(ref pieces);
                    ApplyFeature(accumulator, perspectiveWhite, kingSquare, piece, square, 1);
                }
            }
        }

        internal void UpdateAccumulatorAfterMove(
            Position childPosition,
            UndoState undo,
            bool perspectiveWhite,
            int[] parentAccumulator,
            int[] childAccumulator)
        {
            if (parentAccumulator == null || parentAccumulator.Length < HiddenSize
                || childAccumulator == null || childAccumulator.Length < HiddenSize)
            {
                throw new ArgumentException("NNUE accumulator is too small");
            }

            Piece perspectiveKing = perspectiveWhite ? Piece.WhiteKing : Piece.BlackKing;
            if (undo.MovingPiece == perspectiveKing)
            {
                RefreshAccumulator(childPosition, perspectiveWhite, childAccumulator);
                return;
            }

            Array.Copy(parentAccumulator, childAccumulator, HiddenSize);
            ulong kingBoard = childPosition.PieceBitboard(perspectiveKing);
            if (kingBoard == 0UL)
                throw new InvalidOperationException("NNUE evaluation requires both kings");
            int kingSquare = Bitboards.LeastSignificantBit(kingBoard);
            Move move = undo.Move;

            if (Pieces.TypeOf(undo.MovingPiece) != 5)
                ApplyFeature(childAccumulator, perspectiveWhite, kingSquare, undo.MovingPiece, move.From, -1);
            if (undo.CapturedPiece != Piece.None && Pieces.TypeOf(undo.CapturedPiece) != 5)
                ApplyFeature(childAccumulator, perspectiveWhite, kingSquare, undo.CapturedPiece, undo.CapturedSquare, -1);

            Piece destinationPiece = (move.Flags & MoveFlags.Promotion) != 0
                ? Pieces.PromotionPiece(Pieces.IsWhite(undo.MovingPiece), move.PromotionType)
                : undo.MovingPiece;
            if (Pieces.TypeOf(destinationPiece) != 5)
                ApplyFeature(childAccumulator, perspectiveWhite, kingSquare, destinationPiece, move.To, 1);

            if ((move.Flags & MoveFlags.Castle) != 0)
            {
                int rookFrom;
                int rookTo;
                Piece rook;
                if (move.To == 6) { rookFrom = 7; rookTo = 5; rook = Piece.WhiteRook; }
                else if (move.To == 2) { rookFrom = 0; rookTo = 3; rook = Piece.WhiteRook; }
                else if (move.To == 62) { rookFrom = 63; rookTo = 61; rook = Piece.BlackRook; }
                else if (move.To == 58) { rookFrom = 56; rookTo = 59; rook = Piece.BlackRook; }
                else throw new InvalidOperationException("Invalid castling destination");
                ApplyFeature(childAccumulator, perspectiveWhite, kingSquare, rook, rookFrom, -1);
                ApplyFeature(childAccumulator, perspectiveWhite, kingSquare, rook, rookTo, 1);
            }
        }

        internal void CopyAccumulator(int[] source, int[] destination)
        {
            Array.Copy(source, destination, HiddenSize);
        }

        private void ApplyFeature(
            int[] accumulator,
            bool perspectiveWhite,
            int kingSquare,
            Piece piece,
            int pieceSquare,
            int direction)
        {
            int feature = FeatureIndex(perspectiveWhite, kingSquare, piece, pieceSquare);
            ApplyWeightRow(accumulator, 0, feature, direction);
        }

        private void ApplyWeightRow(
            int[] accumulator,
            int accumulatorOffset,
            int feature,
            int direction)
        {
            ApplyWeightRow(
                accumulator, accumulatorOffset, feature, direction, HiddenSize);
        }

        private void ApplyRelationWeightRow(
            int[] accumulator,
            int accumulatorOffset,
            int feature,
            int direction)
        {
            ApplyWeightRow(
                accumulator,
                accumulatorOffset,
                feature,
                direction,
                _relationNeuronCount);
        }

        private void ApplyWeightRow(
            int[] accumulator,
            int accumulatorOffset,
            int feature,
            int direction,
            int neuronCount)
        {
            int offset = feature * HiddenSize;
#if NET8_0_OR_GREATER
            if (Avx2.IsSupported)
            {
                ApplyWeightRowAvx2(
                    accumulator, accumulatorOffset, offset, direction, neuronCount);
                return;
            }
#endif
            int neuron = 0;
            if (Vector.IsHardwareAccelerated)
            {
                int width = Vector<int>.Count;
                int vectorEnd = neuronCount - width;
                if (direction > 0)
                {
                    for (; neuron <= vectorEnd; neuron += width)
                    {
                        Vector<int> accumulatorValues = new Vector<int>(
                            accumulator, accumulatorOffset + neuron);
                        Vector<int> weights = new Vector<int>(_featureWeights, offset + neuron);
                        (accumulatorValues + weights).CopyTo(
                            accumulator, accumulatorOffset + neuron);
                    }
                }
                else
                {
                    for (; neuron <= vectorEnd; neuron += width)
                    {
                        Vector<int> accumulatorValues = new Vector<int>(
                            accumulator, accumulatorOffset + neuron);
                        Vector<int> weights = new Vector<int>(_featureWeights, offset + neuron);
                        (accumulatorValues - weights).CopyTo(
                            accumulator, accumulatorOffset + neuron);
                    }
                }
            }
            if (direction > 0)
            {
                for (; neuron < neuronCount; ++neuron)
                    accumulator[accumulatorOffset + neuron] += _featureWeights[offset + neuron];
            }
            else
            {
                for (; neuron < neuronCount; ++neuron)
                    accumulator[accumulatorOffset + neuron] -= _featureWeights[offset + neuron];
            }
        }

#if NET8_0_OR_GREATER
        private unsafe void ApplyWeightRowAvx2(
            int[] accumulator,
            int accumulatorOffset,
            int offset,
            int direction,
            int neuronCount)
        {
            int neuron = 0;
            int width = Vector256<int>.Count;
            int vectorEnd = neuronCount - width;
            fixed (int* accumulatorPointer = accumulator)
            fixed (int* weightsPointer = _featureWeights)
            {
                for (; neuron <= vectorEnd; neuron += width)
                {
                    Vector256<int> accumulatorValues = Avx.LoadVector256(
                        accumulatorPointer + accumulatorOffset + neuron);
                    Vector256<int> weights = Avx.LoadVector256(weightsPointer + offset + neuron);
                    Vector256<int> result = direction > 0
                        ? Avx2.Add(accumulatorValues, weights)
                        : Avx2.Subtract(accumulatorValues, weights);
                    Avx.Store(accumulatorPointer + accumulatorOffset + neuron, result);
                }
            }
            if (direction > 0)
            {
                for (; neuron < neuronCount; ++neuron)
                    accumulator[accumulatorOffset + neuron] += _featureWeights[offset + neuron];
            }
            else
            {
                for (; neuron < neuronCount; ++neuron)
                    accumulator[accumulatorOffset + neuron] -= _featureWeights[offset + neuron];
            }
        }
#endif

        private int ClampActivation(int value)
        {
            if (value <= 0) return 0;
            return value >= InputScale ? InputScale : value;
        }

        private static void ValidateHeader(
            uint magic,
            int version,
            int featureCount,
            int hiddenSize,
            int inputScale,
            int outputScale,
            int scoreScale)
        {
            if (magic != FileMagic)
                throw new InvalidDataException("NNUE file has an invalid magic header");
            if (!IsSupportedVersion(version))
                throw new InvalidDataException("NNUE file version is not supported");
            if (featureCount != FeatureCountForVersion(version))
                throw new InvalidDataException("NNUE feature count is not compatible with this engine");
            if (hiddenSize < 1 || hiddenSize > MaximumHiddenSize)
                throw new InvalidDataException("NNUE hidden size is outside the supported range");
            if (inputScale < 1 || inputScale > short.MaxValue
                || outputScale < 1 || outputScale > short.MaxValue
                || scoreScale < 1 || scoreScale > 100000)
            {
                throw new InvalidDataException("NNUE quantization scales are outside the supported range");
            }
        }

        private static void ValidateDenseSizes(int denseSize1, int denseSize2)
        {
            if (denseSize1 < 1 || denseSize1 > MaximumHiddenSize
                || denseSize2 < 1 || denseSize2 > MaximumHiddenSize)
                throw new InvalidDataException("NNUE dense size is outside the supported range");
        }

        private static long ExpectedFileLength(
            int version, int hiddenSize, int denseSize1, int denseSize2)
        {
            long transformerLength = checked(28L
                + hiddenSize * 2L
                + (long)FeatureCountForVersion(version) * hiddenSize * 2L);
            if (!UsesDenseLayers(version))
                return checked(transformerLength + 4L + hiddenSize * 2L * 2L + ChecksumLength);
            return checked(transformerLength
                + 8L
                + denseSize1 * 4L
                + (long)denseSize1 * hiddenSize * 2L * 2L
                + denseSize2 * 4L
                + (long)denseSize2 * denseSize1 * 2L
                + 4L
                + denseSize2 * 2L
                + ChecksumLength);
        }

        private static bool IsSupportedVersion(int version)
        {
            return version == LegacyFormatVersion
                || version == DenseFormatVersion
                || version == FormatVersion;
        }

        private static bool UsesDenseLayers(int version)
        {
            return version >= DenseFormatVersion;
        }

        private static bool UsesRelations(int version)
        {
            return version >= FormatVersion;
        }

        private static int FeatureCountForVersion(int version)
        {
            return UsesRelations(version) ? FeatureCount : HalfKpFeatureCount;
        }

        private static void VerifyChecksum(string path, long fileLength)
        {
            long payloadLength = fileLength - ChecksumLength;
            byte[] actual;
            byte[] expected = new byte[ChecksumLength];
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 hash = SHA256.Create())
            {
                byte[] buffer = new byte[81920];
                long remaining = payloadLength;
                while (remaining > 0)
                {
                    int requested = (int)Math.Min((long)buffer.Length, remaining);
                    int read = stream.Read(buffer, 0, requested);
                    if (read == 0)
                        throw new InvalidDataException("NNUE file ended before its checksum");
                    hash.TransformBlock(buffer, 0, read, buffer, 0);
                    remaining -= read;
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                actual = hash.Hash;
                if (stream.Read(expected, 0, expected.Length) != expected.Length)
                    throw new InvalidDataException("NNUE checksum is missing");
            }

            int difference = 0;
            for (int index = 0; index < ChecksumLength; ++index)
                difference |= actual[index] ^ expected[index];
            if (difference != 0)
                throw new InvalidDataException("NNUE checksum verification failed");
        }

        private static void AppendChecksum(string path)
        {
            byte[] checksum;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 hash = SHA256.Create())
                checksum = hash.ComputeHash(stream);
            using (FileStream stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None))
                stream.Write(checksum, 0, checksum.Length);
        }

        private static short[] ReadInt16Array(BinaryReader reader, int count)
        {
            short[] values = new short[count];
            for (int index = 0; index < count; ++index)
                values[index] = reader.ReadInt16();
            return values;
        }

        private static int[] ReadInt32Array(BinaryReader reader, int count)
        {
            int[] values = new int[count];
            for (int index = 0; index < count; ++index)
                values[index] = reader.ReadInt32();
            return values;
        }

        private static int[] Expand(short[] values)
        {
            int[] expanded = new int[values.Length];
            for (int index = 0; index < values.Length; ++index)
                expanded[index] = values[index];
            return expanded;
        }

        private static void WriteInt16Array(BinaryWriter writer, int[] values)
        {
            for (int index = 0; index < values.Length; ++index)
                writer.Write((short)values[index]);
        }

        private static void WriteInt32Array(BinaryWriter writer, int[] values)
        {
            for (int index = 0; index < values.Length; ++index)
                writer.Write(values[index]);
        }
    }
}
