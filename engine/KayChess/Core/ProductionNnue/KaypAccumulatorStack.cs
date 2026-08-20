using System;

namespace KayChess.Core.ProductionNnue
{
    /// <summary>
    /// Thread local lazy transformer and PSQT accumulator stack for KAYP v1.
    /// It is not connected to the active search or evaluation paths.
    /// </summary>
    internal sealed class KaypAccumulatorStack
    {
        private const int MaximumRemovedFeatures = 2;
        private const int MaximumAddedFeatures = 2;

        private readonly KaypNetwork _network;
        private readonly ProductionNnueExecutionMode _mode;
        private readonly int _capacity;
        private readonly short[] _accumulators;
        private readonly long[] _psqtAccumulators;
        private readonly int[] _featureScratch;
        private readonly byte[] _headInputs;
        private readonly short[] _widenedHeadInputs;
        private readonly ulong[] _positionKeys;
        private readonly bool[] _whiteComputed;
        private readonly bool[] _blackComputed;
        private readonly bool[] _whiteRequiresRefresh;
        private readonly bool[] _blackRequiresRefresh;
        private readonly byte[] _whiteRemovedCounts;
        private readonly byte[] _whiteAddedCounts;
        private readonly byte[] _blackRemovedCounts;
        private readonly byte[] _blackAddedCounts;
        private readonly int[] _whiteRemoved;
        private readonly int[] _whiteAdded;
        private readonly int[] _blackRemoved;
        private readonly int[] _blackAdded;

        private int _ply;
        private bool _initialized;

        internal KaypAccumulatorStack(
            KaypNetwork network,
            int maximumPly,
            ProductionNnueExecutionMode mode)
        {
            if (network == null)
                throw new ArgumentNullException("network");
            if (maximumPly < 1)
                throw new ArgumentOutOfRangeException("maximumPly");
            ProductionNnueNetwork.ResolveExecutionMode(mode);

            _network = network;
            _mode = mode;
            _capacity = checked(maximumPly + 1);
            _accumulators = new short[checked(
                _capacity * 2 * KaypNetwork.HiddenSize)];
            _psqtAccumulators = new long[checked(
                _capacity * 2 * KaypNetwork.PsqtBucketCount)];
            _featureScratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
            _headInputs = new byte[KaypNetwork.HeadInputCount];
            _widenedHeadInputs = new short[KaypNetwork.HeadInputCount];
            _positionKeys = new ulong[_capacity];
            _whiteComputed = new bool[_capacity];
            _blackComputed = new bool[_capacity];
            _whiteRequiresRefresh = new bool[_capacity];
            _blackRequiresRefresh = new bool[_capacity];
            _whiteRemovedCounts = new byte[_capacity];
            _whiteAddedCounts = new byte[_capacity];
            _blackRemovedCounts = new byte[_capacity];
            _blackAddedCounts = new byte[_capacity];
            _whiteRemoved = new int[checked(_capacity * MaximumRemovedFeatures)];
            _whiteAdded = new int[checked(_capacity * MaximumAddedFeatures)];
            _blackRemoved = new int[checked(_capacity * MaximumRemovedFeatures)];
            _blackAdded = new int[checked(_capacity * MaximumAddedFeatures)];
        }

        internal int CurrentPly { get { return _ply; } }

        internal long AccumulatorBytes
        {
            get
            {
                return (long)_accumulators.Length * sizeof(short)
                    + (long)_psqtAccumulators.Length * sizeof(long);
            }
        }

        internal long RetainedArrayPayloadBytes
        {
            get
            {
                return AccumulatorBytes
                    + (long)_featureScratch.Length * sizeof(int)
                    + _headInputs.Length
                    + (long)_widenedHeadInputs.Length * sizeof(short)
                    + (long)_positionKeys.Length * sizeof(ulong)
                    + _whiteComputed.Length + _blackComputed.Length
                    + _whiteRequiresRefresh.Length + _blackRequiresRefresh.Length
                    + _whiteRemovedCounts.Length + _whiteAddedCounts.Length
                    + _blackRemovedCounts.Length + _blackAddedCounts.Length
                    + (long)(_whiteRemoved.Length + _whiteAdded.Length
                        + _blackRemoved.Length + _blackAdded.Length) * sizeof(int);
            }
        }

        internal void Reset(Position position)
        {
            if (position == null)
                throw new ArgumentNullException("position");

            Array.Clear(_whiteComputed, 0, _whiteComputed.Length);
            Array.Clear(_blackComputed, 0, _blackComputed.Length);
            _ply = 0;
            _positionKeys[0] = position.Key;
            _network.RefreshAccumulator(
                position,
                true,
                _accumulators,
                AccumulatorOffset(0, true),
                _psqtAccumulators,
                PsqtOffset(0, true),
                _featureScratch,
                _mode);
            _network.RefreshAccumulator(
                position,
                false,
                _accumulators,
                AccumulatorOffset(0, false),
                _psqtAccumulators,
                PsqtOffset(0, false),
                _featureScratch,
                _mode);
            _whiteComputed[0] = true;
            _blackComputed[0] = true;
            _initialized = true;
        }

        internal void PushMove(Position childPosition, UndoState undo)
        {
            if (!_initialized)
                throw new InvalidOperationException("KAYP stack is not initialized");
            if (childPosition == null)
                throw new ArgumentNullException("childPosition");
            if (_ply + 1 >= _capacity)
                throw new InvalidOperationException("KAYP stack capacity exceeded");
            if (_positionKeys[_ply] != undo.Key)
                throw new InvalidOperationException("KAYP move delta does not match its parent");

            ++_ply;
            ClearPlyMetadata(_ply);
            _positionKeys[_ply] = childPosition.Key;
            RecordMoveDelta(childPosition, undo, true);
            RecordMoveDelta(childPosition, undo, false);
        }

        internal void PushNull(Position childPosition, NullUndoState undo)
        {
            if (!_initialized)
                throw new InvalidOperationException("KAYP stack is not initialized");
            if (childPosition == null)
                throw new ArgumentNullException("childPosition");
            if (_ply + 1 >= _capacity)
                throw new InvalidOperationException("KAYP stack capacity exceeded");
            if (_positionKeys[_ply] != undo.Key)
                throw new InvalidOperationException("KAYP null delta does not match its parent");

            ++_ply;
            ClearPlyMetadata(_ply);
            _positionKeys[_ply] = childPosition.Key;
        }

        internal void Pop()
        {
            if (!_initialized || _ply == 0)
                throw new InvalidOperationException("KAYP stack is already at its root");
            --_ply;
        }

        internal void CopyCurrentState(
            Position position,
            bool perspectiveWhite,
            short[] destinationAccumulator,
            long[] destinationPsqt)
        {
            if (destinationAccumulator == null
                || destinationAccumulator.Length < KaypNetwork.HiddenSize)
            {
                throw new ArgumentException(
                    "The destination KAYP accumulator is too small",
                    "destinationAccumulator");
            }
            if (destinationPsqt == null
                || destinationPsqt.Length < KaypNetwork.PsqtBucketCount)
            {
                throw new ArgumentException(
                    "The destination KAYP PSQT accumulator is too small",
                    "destinationPsqt");
            }
            EnsureCurrent(position, perspectiveWhite);
            Array.Copy(
                _accumulators,
                AccumulatorOffset(_ply, perspectiveWhite),
                destinationAccumulator,
                0,
                KaypNetwork.HiddenSize);
            Array.Copy(
                _psqtAccumulators,
                PsqtOffset(_ply, perspectiveWhite),
                destinationPsqt,
                0,
                KaypNetwork.PsqtBucketCount);
        }

        internal KaypEvaluationResult EvaluateCurrent(Position position)
        {
            EnsureCurrent(position, true);
            EnsureCurrent(position, false);
            return _network.EvaluateAccumulatorsDetailed(
                position,
                _accumulators,
                AccumulatorOffset(_ply, true),
                _accumulators,
                AccumulatorOffset(_ply, false),
                _psqtAccumulators,
                PsqtOffset(_ply, true),
                _psqtAccumulators,
                PsqtOffset(_ply, false),
                _mode,
                _headInputs,
                _widenedHeadInputs);
        }

        internal void EnsureCurrent(Position position)
        {
            EnsureCurrent(position, true);
            EnsureCurrent(position, false);
        }

        private void EnsureCurrent(Position position, bool perspectiveWhite)
        {
            if (!_initialized)
                throw new InvalidOperationException("KAYP stack is not initialized");
            if (position == null)
                throw new ArgumentNullException("position");
            if (_positionKeys[_ply] != position.Key)
                throw new InvalidOperationException("KAYP stack position does not match its ply");

            bool[] computed = perspectiveWhite ? _whiteComputed : _blackComputed;
            if (computed[_ply])
                return;

            int ancestor = _ply - 1;
            while (ancestor >= 0 && !computed[ancestor])
                --ancestor;
            if (ancestor < 0)
                throw new InvalidOperationException("KAYP stack has no materialized ancestor");

            bool[] refreshFlags = perspectiveWhite
                ? _whiteRequiresRefresh : _blackRequiresRefresh;
            for (int depth = ancestor + 1; depth <= _ply; ++depth)
            {
                if (refreshFlags[depth])
                {
                    _network.RefreshAccumulator(
                        position,
                        perspectiveWhite,
                        _accumulators,
                        AccumulatorOffset(_ply, perspectiveWhite),
                        _psqtAccumulators,
                        PsqtOffset(_ply, perspectiveWhite),
                        _featureScratch,
                        _mode);
                    computed[_ply] = true;
                    return;
                }
            }

            int destinationAccumulatorOffset = AccumulatorOffset(
                _ply, perspectiveWhite);
            int destinationPsqtOffset = PsqtOffset(_ply, perspectiveWhite);
            _network.CopyAccumulatorState(
                _accumulators,
                AccumulatorOffset(ancestor, perspectiveWhite),
                _psqtAccumulators,
                PsqtOffset(ancestor, perspectiveWhite),
                _accumulators,
                destinationAccumulatorOffset,
                _psqtAccumulators,
                destinationPsqtOffset);
            ApplyRecordedDeltas(
                ancestor + 1,
                _ply,
                perspectiveWhite,
                destinationAccumulatorOffset,
                destinationPsqtOffset);
            computed[_ply] = true;
        }

        private void ApplyRecordedDeltas(
            int firstDepth,
            int lastDepth,
            bool perspectiveWhite,
            int accumulatorOffset,
            int psqtOffset)
        {
            byte[] removedCounts = perspectiveWhite
                ? _whiteRemovedCounts : _blackRemovedCounts;
            byte[] addedCounts = perspectiveWhite
                ? _whiteAddedCounts : _blackAddedCounts;
            int[] removed = perspectiveWhite ? _whiteRemoved : _blackRemoved;
            int[] added = perspectiveWhite ? _whiteAdded : _blackAdded;

            for (int depth = firstDepth; depth <= lastDepth; ++depth)
            {
                int removedOffset = depth * MaximumRemovedFeatures;
                for (int index = 0; index < removedCounts[depth]; ++index)
                {
                    _network.ApplyFeature(
                        _accumulators,
                        accumulatorOffset,
                        _psqtAccumulators,
                        psqtOffset,
                        removed[removedOffset + index],
                        -1,
                        _mode);
                }
                int addedOffset = depth * MaximumAddedFeatures;
                for (int index = 0; index < addedCounts[depth]; ++index)
                {
                    _network.ApplyFeature(
                        _accumulators,
                        accumulatorOffset,
                        _psqtAccumulators,
                        psqtOffset,
                        added[addedOffset + index],
                        1,
                        _mode);
                }
            }
        }

        private void RecordMoveDelta(
            Position childPosition,
            UndoState undo,
            bool perspectiveWhite)
        {
            Piece perspectiveKing = perspectiveWhite
                ? Piece.WhiteKing : Piece.BlackKing;
            if (undo.MovingPiece == perspectiveKing)
            {
                if (perspectiveWhite)
                    _whiteRequiresRefresh[_ply] = true;
                else
                    _blackRequiresRefresh[_ply] = true;
                return;
            }

            ulong kingBoard = childPosition.PieceBitboard(perspectiveKing);
            if (kingBoard == 0UL)
                throw new InvalidOperationException("KAYP requires both kings");
            int kingSquare = Bitboards.LeastSignificantBit(kingBoard);
            Move move = undo.Move;

            AddRemovedFeature(
                perspectiveWhite,
                HalfKAv2Hm.FeatureIndex(
                    perspectiveWhite, kingSquare, undo.MovingPiece, move.From));
            if (undo.CapturedPiece != Piece.None)
            {
                AddRemovedFeature(
                    perspectiveWhite,
                    HalfKAv2Hm.FeatureIndex(
                        perspectiveWhite,
                        kingSquare,
                        undo.CapturedPiece,
                        undo.CapturedSquare));
            }

            Piece destinationPiece = (move.Flags & MoveFlags.Promotion) != 0
                ? Pieces.PromotionPiece(
                    Pieces.IsWhite(undo.MovingPiece), move.PromotionType)
                : undo.MovingPiece;
            AddAddedFeature(
                perspectiveWhite,
                HalfKAv2Hm.FeatureIndex(
                    perspectiveWhite, kingSquare, destinationPiece, move.To));

            if ((move.Flags & MoveFlags.Castle) != 0)
            {
                int rookFrom;
                int rookTo;
                Piece rook;
                GetCastlingRook(move.To, out rookFrom, out rookTo, out rook);
                AddRemovedFeature(
                    perspectiveWhite,
                    HalfKAv2Hm.FeatureIndex(
                        perspectiveWhite, kingSquare, rook, rookFrom));
                AddAddedFeature(
                    perspectiveWhite,
                    HalfKAv2Hm.FeatureIndex(
                        perspectiveWhite, kingSquare, rook, rookTo));
            }
        }

        private void AddRemovedFeature(bool perspectiveWhite, int feature)
        {
            byte[] counts = perspectiveWhite
                ? _whiteRemovedCounts : _blackRemovedCounts;
            int count = counts[_ply];
            if (count >= MaximumRemovedFeatures)
                throw new InvalidOperationException("KAYP removed delta overflow");
            int[] features = perspectiveWhite ? _whiteRemoved : _blackRemoved;
            features[_ply * MaximumRemovedFeatures + count] = feature;
            counts[_ply] = (byte)(count + 1);
        }

        private void AddAddedFeature(bool perspectiveWhite, int feature)
        {
            byte[] counts = perspectiveWhite
                ? _whiteAddedCounts : _blackAddedCounts;
            int count = counts[_ply];
            if (count >= MaximumAddedFeatures)
                throw new InvalidOperationException("KAYP added delta overflow");
            int[] features = perspectiveWhite ? _whiteAdded : _blackAdded;
            features[_ply * MaximumAddedFeatures + count] = feature;
            counts[_ply] = (byte)(count + 1);
        }

        private void ClearPlyMetadata(int depth)
        {
            _whiteComputed[depth] = false;
            _blackComputed[depth] = false;
            _whiteRequiresRefresh[depth] = false;
            _blackRequiresRefresh[depth] = false;
            _whiteRemovedCounts[depth] = 0;
            _whiteAddedCounts[depth] = 0;
            _blackRemovedCounts[depth] = 0;
            _blackAddedCounts[depth] = 0;
        }

        private static void GetCastlingRook(
            int kingDestination,
            out int rookFrom,
            out int rookTo,
            out Piece rook)
        {
            if (kingDestination == 6)
            {
                rookFrom = 7;
                rookTo = 5;
                rook = Piece.WhiteRook;
            }
            else if (kingDestination == 2)
            {
                rookFrom = 0;
                rookTo = 3;
                rook = Piece.WhiteRook;
            }
            else if (kingDestination == 62)
            {
                rookFrom = 63;
                rookTo = 61;
                rook = Piece.BlackRook;
            }
            else if (kingDestination == 58)
            {
                rookFrom = 56;
                rookTo = 59;
                rook = Piece.BlackRook;
            }
            else
            {
                throw new InvalidOperationException("Invalid castling destination");
            }
        }

        private static int AccumulatorOffset(int depth, bool perspectiveWhite)
        {
            return (depth * 2 + (perspectiveWhite ? 0 : 1))
                * KaypNetwork.HiddenSize;
        }

        private static int PsqtOffset(int depth, bool perspectiveWhite)
        {
            return (depth * 2 + (perspectiveWhite ? 0 : 1))
                * KaypNetwork.PsqtBucketCount;
        }
    }
}
