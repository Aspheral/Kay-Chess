using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using KayChess.Core;

namespace KayChess.Search
{
    public sealed class SearchLimits
    {
        public int Depth = 128;
        public ulong Nodes;
        public long SoftTimeMilliseconds = 1000;
        public long HardTimeMilliseconds = 1000;
        public bool Infinite;
        public CancellationToken CancellationToken;
    }

    public sealed class SearchInfo
    {
        public int Depth;
        public int SelectiveDepth;
        public int Score;
        public ulong Nodes;
        public long ElapsedMilliseconds;
        public Move[] PrincipalVariation = new Move[0];
    }

    public sealed class SearchResult
    {
        public Move BestMove = Move.None;
        public int Score;
        public int Depth;
        public int SelectiveDepth;
        public ulong Nodes;
        public long ElapsedMilliseconds;
        public Move[] PrincipalVariation = new Move[0];
    }

    /// <summary>
    /// Iterative-deepening PVS search with aspiration windows, quiescence,
    /// transposition table, null-move pruning, check extensions, LMR, killers,
    /// and history ordering.
    /// </summary>
    public sealed class Searcher
    {
        public const int Infinity = 32000;
        public const int MateScore = 30000;
        public const int MaximumPly = 128;
        public const int MaximumHashMegabytes = 2048;

        private const byte ExactBound = 1;
        private const byte LowerBound = 2;
        private const byte UpperBound = 3;

        private struct TranspositionEntry
        {
            public ulong Key;
            public uint MoveData;
            public short Score;
            public short Depth;
            public byte Bound;
            public byte Age;
        }

        /// <summary>
        /// A lock-free-read, striped-write transposition table shared by Lazy
        /// SMP workers. Payload is written before the key and readers verify
        /// the key twice, so a racing replacement can only cause a cache miss.
        /// </summary>
        private sealed class SharedTranspositionTable
        {
            private readonly object[] _writeLocks;
            private long[] _keys;
            private long[] _payloads;
            private int _generation;
            private int _allocatedMegabytes;

            internal SharedTranspositionTable(int hashMegabytes)
            {
                _writeLocks = new object[256];
                for (int index = 0; index < _writeLocks.Length; ++index)
                    _writeLocks[index] = new object();
                Resize(hashMegabytes);
            }

            internal byte NewGeneration()
            {
                return (byte)(Interlocked.Increment(ref _generation) & 0x7F);
            }

            internal void Resize(int hashMegabytes)
            {
                int bounded = hashMegabytes < 1 ? 1
                    : (hashMegabytes > MaximumHashMegabytes ? MaximumHashMegabytes : hashMegabytes);
                long requestedBytes = (long)bounded * 1024L * 1024L;
                const int entryBytes = sizeof(long) * 2;
                long maximumEntries = requestedBytes / entryBytes;
                int count = 1;
                while ((long)count * 2L <= maximumEntries && count < (1 << 27))
                    count <<= 1;

                // Allocate both arrays before publishing either. If allocation
                // fails, readers keep using the previous matching pair.
                long[] keys = new long[count];
                long[] payloads = new long[count];
                _keys = keys;
                _payloads = payloads;
                _allocatedMegabytes = (int)((long)count * entryBytes / (1024L * 1024L));
                _generation = 0;
            }

            internal int AllocatedMegabytes
            {
                get { return _allocatedMegabytes; }
            }

            internal void Clear()
            {
                Array.Clear(_keys, 0, _keys.Length);
                Array.Clear(_payloads, 0, _payloads.Length);
                _generation = 0;
            }

            internal bool TryGet(ulong key, out TranspositionEntry entry)
            {
                long[] keys = _keys;
                long[] payloads = _payloads;
                int index = (int)(key & (ulong)(keys.Length - 1));
                ulong storedKey;
                ulong payload;
                if (!TryReadSlot(keys, payloads, index, out storedKey, out payload)
                    || storedKey != key)
                {
                    entry = new TranspositionEntry();
                    return false;
                }
                entry = Unpack(storedKey, payload);
                return true;
            }

            internal void Store(ulong key, TranspositionEntry entry)
            {
                long[] keys = _keys;
                long[] payloads = _payloads;
                int index = (int)(key & (ulong)(keys.Length - 1));
                lock (_writeLocks[index & (_writeLocks.Length - 1)])
                {
                    ulong currentKey = unchecked((ulong)Volatile.Read(ref keys[index]));
                    if (currentKey != 0UL)
                    {
                        TranspositionEntry current = Unpack(
                            currentKey,
                            unchecked((ulong)Volatile.Read(ref payloads[index])));
                        if (currentKey == key && current.Depth > entry.Depth)
                            return;
                        if (currentKey != key && current.Age == entry.Age && current.Depth > entry.Depth)
                            return;
                    }

                    Volatile.Write(ref keys[index], 0L);
                    Volatile.Write(ref payloads[index], unchecked((long)Pack(entry)));
                    Volatile.Write(ref keys[index], unchecked((long)key));
                }
            }

            internal int HashFullPermill(byte age)
            {
                long[] keys = _keys;
                long[] payloads = _payloads;
                int samples = Math.Min(1000, keys.Length);
                int occupied = 0;
                for (int index = 0; index < samples; ++index)
                {
                    ulong key;
                    ulong payload;
                    if (TryReadSlot(keys, payloads, index, out key, out payload)
                        && key != 0UL
                        && Unpack(key, payload).Age == age)
                    {
                        ++occupied;
                    }
                }
                return samples == 0 ? 0 : occupied * 1000 / samples;
            }

            private static bool TryReadSlot(
                long[] keys,
                long[] payloads,
                int index,
                out ulong key,
                out ulong payload)
            {
                for (int attempt = 0; attempt < 3; ++attempt)
                {
                    long first = Volatile.Read(ref keys[index]);
                    if (first == 0L)
                    {
                        key = 0UL;
                        payload = 0UL;
                        return false;
                    }
                    long data = Volatile.Read(ref payloads[index]);
                    long second = Volatile.Read(ref keys[index]);
                    if (first == second && second != 0L)
                    {
                        key = unchecked((ulong)second);
                        payload = unchecked((ulong)data);
                        return true;
                    }
                }
                key = 0UL;
                payload = 0UL;
                return false;
            }

            private static ulong Pack(TranspositionEntry entry)
            {
                ulong payload = entry.MoveData;
                payload |= (ulong)(ushort)entry.Score << 32;
                payload |= (ulong)(entry.Depth & 0x7F) << 48;
                payload |= (ulong)(entry.Bound & 0x03) << 55;
                payload |= (ulong)(entry.Age & 0x7F) << 57;
                return payload;
            }

            private static TranspositionEntry Unpack(ulong key, ulong payload)
            {
                return new TranspositionEntry
                {
                    Key = key,
                    MoveData = (uint)payload,
                    Score = unchecked((short)((payload >> 32) & 0xFFFFUL)),
                    Depth = (short)((payload >> 48) & 0x7FUL),
                    Bound = (byte)((payload >> 55) & 0x03UL),
                    Age = (byte)((payload >> 57) & 0x7FUL)
                };
            }
        }

        private struct EvaluationEntry
        {
            public ulong Key;
            public int Score;
            public bool Valid;
        }

        private readonly Move[][] _moveBuffers;
        private readonly int[][] _moveScores;
        private readonly int[][] _exchangeScores;
        private readonly int[][] _seeGains;
        private readonly Move[,] _killers;
        private readonly Move[] _counterMoves;
        private readonly Move[] _currentMoves;
        private readonly Move[][] _quietMovesTried;
        private readonly int[] _historyHeuristic;
        private readonly EvaluationEntry[] _evaluationCache;
        private readonly Evaluation.PawnCache _pawnCache;
        private readonly Move[,] _pvTable;
        private readonly int[] _pvLength;
        private readonly List<ulong> _searchHistory;
        private readonly Stopwatch _clock;

        private readonly SharedTranspositionTable _transpositionTable;
        private volatile bool _stopped;
        private ulong _nodes;
        private ulong _nodeLimit;
        private long _hardTimeMilliseconds;
        private CancellationToken _cancellationToken;
        private int _selectiveDepth;
        private byte _age;
        private ulong _evaluationCacheHits;
        private ulong _evaluationCacheMisses;
        private NnueNetwork _nnueNetwork;
        private int _nnueBlendPercent = 100;
        private bool _nnueResidualMode;
        private bool _passedPawnKingProximity = true;
        private int[] _nnueWhiteAccumulator;
        private int[] _nnueBlackAccumulator;
        private int[][] _nnueWhiteStack;
        private int[][] _nnueBlackStack;
        private int[][] _nnueWhiteRelationStack;
        private int[][] _nnueBlackRelationStack;
        private int[] _nnueRelationBeforeScratch;
        private int[] _nnueRelationAfterScratch;
        private ulong[] _nnueBeforePieceScratch;
        private bool[] _nnueRelationValid;
        private UndoState[] _nnueRelationUndo;
        private int[] _nnueDenseInputScratch;
        private int[] _nnueDense1Scratch;
        private int[] _nnueDense2Scratch;

        public Searcher(int hashMegabytes)
            : this(new SharedTranspositionTable(hashMegabytes))
        {
        }

        internal Searcher(Searcher sharedWith)
            : this(sharedWith == null
                ? throw new ArgumentNullException("sharedWith")
                : sharedWith._transpositionTable)
        {
        }

        private Searcher(SharedTranspositionTable transpositionTable)
        {
            _transpositionTable = transpositionTable;
            _moveBuffers = new Move[MaximumPly][];
            _moveScores = new int[MaximumPly][];
            _exchangeScores = new int[MaximumPly][];
            _seeGains = new int[MaximumPly][];
            for (int ply = 0; ply < MaximumPly; ++ply)
            {
                _moveBuffers[ply] = new Move[Position.MaximumMoves];
                _moveScores[ply] = new int[Position.MaximumMoves];
                _exchangeScores[ply] = new int[Position.MaximumMoves];
                _seeGains[ply] = new int[32];
            }
            _killers = new Move[MaximumPly, 2];
            _counterMoves = new Move[64 * 64];
            _currentMoves = new Move[MaximumPly];
            _quietMovesTried = new Move[MaximumPly][];
            for (int ply = 0; ply < MaximumPly; ++ply)
                _quietMovesTried[ply] = new Move[Position.MaximumMoves];
            _historyHeuristic = new int[2 * 64 * 64];
            _evaluationCache = new EvaluationEntry[1 << 16];
            _pawnCache = new Evaluation.PawnCache();
            _pvTable = new Move[MaximumPly, MaximumPly];
            _pvLength = new int[MaximumPly];
            _searchHistory = new List<ulong>(MaximumPly + 256);
            _clock = new Stopwatch();
        }

        public Searcher()
            : this(64)
        {
        }

        public void Stop()
        {
            _stopped = true;
        }

        public void Clear()
        {
            Clear(true);
        }

        internal void ClearLocalState()
        {
            Clear(false);
        }

        private void Clear(bool clearTranspositionTable)
        {
            if (clearTranspositionTable)
                _transpositionTable.Clear();
            Array.Clear(_evaluationCache, 0, _evaluationCache.Length);
            _pawnCache.Clear();
            Array.Clear(_killers, 0, _killers.Length);
            Array.Clear(_counterMoves, 0, _counterMoves.Length);
            Array.Clear(_currentMoves, 0, _currentMoves.Length);
            Array.Clear(_historyHeuristic, 0, _historyHeuristic.Length);
            _age = 0;
        }

        internal ulong NodesSearched
        {
            get { return _nodes; }
        }

        public ulong EvaluationCacheHits
        {
            get { return _evaluationCacheHits; }
        }

        public ulong EvaluationCacheMisses
        {
            get { return _evaluationCacheMisses; }
        }

        public ulong PawnCacheHits
        {
            get { return _pawnCache.Hits; }
        }

        public ulong PawnCacheMisses
        {
            get { return _pawnCache.Misses; }
        }

        public bool UsingNnue
        {
            get { return _nnueNetwork != null; }
        }

        public int NnueBlendPercent
        {
            get { return _nnueBlendPercent; }
        }

        public bool NnueResidualMode
        {
            get { return _nnueResidualMode; }
        }

        public bool PassedPawnKingProximity
        {
            get { return _passedPawnKingProximity; }
        }

        public void SetNnue(NnueNetwork network)
        {
            _nnueNetwork = network;
            int hiddenSize = network == null ? 0 : network.HiddenSize;
            _nnueWhiteAccumulator = new int[hiddenSize];
            _nnueBlackAccumulator = new int[hiddenSize];
            _nnueDenseInputScratch = new int[network == null ? 0 : hiddenSize * 2];
            _nnueDense1Scratch = new int[network == null ? 0 : network.DenseSize1];
            _nnueDense2Scratch = new int[network == null ? 0 : network.DenseSize2];
            _nnueWhiteStack = new int[MaximumPly][];
            _nnueBlackStack = new int[MaximumPly][];
            _nnueWhiteRelationStack = new int[MaximumPly][];
            _nnueBlackRelationStack = new int[MaximumPly][];
            for (int ply = 0; ply < MaximumPly; ++ply)
            {
                _nnueWhiteStack[ply] = new int[hiddenSize];
                _nnueBlackStack[ply] = new int[hiddenSize];
                _nnueWhiteRelationStack[ply] = new int[hiddenSize];
                _nnueBlackRelationStack[ply] = new int[hiddenSize];
            }
            _nnueRelationBeforeScratch = new int[NnueNetwork.MaximumRelationKeys];
            _nnueRelationAfterScratch = new int[NnueNetwork.MaximumRelationKeys];
            _nnueBeforePieceScratch = new ulong[12];
            _nnueRelationValid = new bool[MaximumPly];
            _nnueRelationUndo = new UndoState[MaximumPly];
            Clear();
        }

        public void SetNnueBlend(int percent)
        {
            _nnueBlendPercent = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
            Clear();
        }

        public void SetNnueResidual(bool enabled)
        {
            _nnueResidualMode = enabled;
            Clear();
        }

        public void SetPassedPawnKingProximity(bool enabled)
        {
            if (_passedPawnKingProximity == enabled)
                return;
            _passedPawnKingProximity = enabled;
            Clear();
        }

        public int Evaluate(Position position)
        {
            if (position == null) throw new ArgumentNullException("position");
            int exactEndgameScore;
            if (EndgameBitbases.TryEvaluate(position, out exactEndgameScore))
                return exactEndgameScore;
            if (_nnueNetwork == null || _nnueBlendPercent == 0)
                return Evaluation.Evaluate(
                    position, null, _passedPawnKingProximity);
            int nnue = _nnueNetwork.Evaluate(
                position, _nnueWhiteAccumulator, _nnueBlackAccumulator,
                _nnueDenseInputScratch, _nnueDense1Scratch, _nnueDense2Scratch);
            if (_nnueResidualMode)
                return Evaluation.Evaluate(position, null, _passedPawnKingProximity)
                    + nnue * _nnueBlendPercent / 100;
            if (_nnueBlendPercent == 100)
                return nnue;
            return BlendEvaluations(
                Evaluation.Evaluate(position, null, _passedPawnKingProximity), nnue);
        }

        public void ResizeHash(int hashMegabytes)
        {
            _transpositionTable.Resize(hashMegabytes);
            _age = 0;
        }

        internal int AllocatedHashMegabytesForValidation
        {
            get { return _transpositionTable.AllocatedMegabytes; }
        }

        public int HashFullPermill()
        {
            return _transpositionTable.HashFullPermill(_age);
        }

        public SearchResult Search(
            Position position,
            IList<ulong> gameHistory,
            SearchLimits limits,
            Action<SearchInfo> informationCallback)
        {
            return SearchShared(
                position,
                gameHistory,
                limits,
                informationCallback,
                0,
                _transpositionTable.NewGeneration());
        }

        internal byte BeginSharedSearch()
        {
            return _transpositionTable.NewGeneration();
        }

        internal SearchResult SearchShared(
            Position position,
            IList<ulong> gameHistory,
            SearchLimits limits,
            Action<SearchInfo> informationCallback,
            int rootMoveOffset,
            byte generation)
        {
            if (position == null) throw new ArgumentNullException("position");
            if (limits == null) throw new ArgumentNullException("limits");

            _stopped = false;
            _nodes = 0UL;
            _nodeLimit = limits.Nodes;
            _hardTimeMilliseconds = limits.Infinite ? long.MaxValue : Math.Max(1L, limits.HardTimeMilliseconds);
            _cancellationToken = limits.CancellationToken;
            _selectiveDepth = 0;
            _evaluationCacheHits = 0UL;
            _evaluationCacheMisses = 0UL;
            _pawnCache.ResetStatistics();
            Array.Clear(_currentMoves, 0, _currentMoves.Length);
            _age = (byte)(generation & 0x7F);
            _searchHistory.Clear();
            if (gameHistory != null)
            {
                for (int i = 0; i < gameHistory.Count; ++i)
                    _searchHistory.Add(gameHistory[i]);
            }
            if (_searchHistory.Count == 0 || _searchHistory[_searchHistory.Count - 1] != position.Key)
                _searchHistory.Add(position.Key);

            if (_nnueNetwork != null && _nnueBlendPercent != 0)
            {
                _nnueNetwork.RefreshAccumulator(position, true, _nnueWhiteStack[0]);
                _nnueNetwork.RefreshAccumulator(position, false, _nnueBlackStack[0]);
                if (_nnueNetwork.UsesIncrementalRelations)
                {
                    Array.Clear(_nnueRelationValid, 0, _nnueRelationValid.Length);
                    _nnueNetwork.RefreshRelationAccumulators(
                        position,
                        _nnueWhiteRelationStack[0],
                        _nnueBlackRelationStack[0],
                        _nnueRelationAfterScratch);
                    _nnueRelationValid[0] = true;
                }
            }

            // A direct library caller may not have performed the UCI readiness
            // warm-up. Keep one-time KPK generation outside the search clock.
            int exactEndgameScore;
            EndgameBitbases.TryEvaluate(position, out exactEndgameScore);

            _clock.Restart();
            Move[] rootBuffer = _moveBuffers[0];
            int rootCount = position.GenerateLegalMoves(rootBuffer);
            SearchResult completed = new SearchResult();
            if (rootCount == 0)
            {
                completed.Score = position.IsInCheck(position.WhiteToMove) ? -MateScore : 0;
                completed.Nodes = _nodes;
                completed.ElapsedMilliseconds = _clock.ElapsedMilliseconds;
                return completed;
            }

            int normalizedRootOffset = rootMoveOffset % rootCount;
            if (normalizedRootOffset < 0)
                normalizedRootOffset += rootCount;
            completed.BestMove = rootBuffer[normalizedRootOffset];
            int maximumDepth = limits.Depth < 1 ? 1 : (limits.Depth >= MaximumPly ? MaximumPly - 1 : limits.Depth);
            int previousScore = 0;
            for (int depth = 1; depth <= maximumDepth && !ShouldStop(); ++depth)
            {
                int window = depth >= 5 ? 24 : Infinity;
                int alpha = window == Infinity ? -Infinity : Math.Max(-Infinity, previousScore - window);
                int beta = window == Infinity ? Infinity : Math.Min(Infinity, previousScore + window);
                RootIteration iteration;

                while (true)
                {
                    iteration = SearchRoot(position, depth, alpha, beta, completed.BestMove);
                    if (_stopped)
                        break;
                    if (iteration.Score <= alpha && alpha > -Infinity)
                    {
                        window *= 2;
                        alpha = Math.Max(-Infinity, previousScore - window);
                        beta = Math.Min(Infinity, previousScore + window);
                        continue;
                    }
                    if (iteration.Score >= beta && beta < Infinity)
                    {
                        window *= 2;
                        alpha = Math.Max(-Infinity, previousScore - window);
                        beta = Math.Min(Infinity, previousScore + window);
                        continue;
                    }
                    break;
                }

                if (_stopped)
                    break;

                previousScore = iteration.Score;
                completed.BestMove = iteration.BestMove;
                completed.Score = iteration.Score;
                completed.Depth = depth;
                completed.SelectiveDepth = _selectiveDepth;
                completed.Nodes = _nodes;
                completed.ElapsedMilliseconds = _clock.ElapsedMilliseconds;
                completed.PrincipalVariation = iteration.PrincipalVariation;

                if (informationCallback != null)
                {
                    informationCallback(new SearchInfo
                    {
                        Depth = completed.Depth,
                        SelectiveDepth = completed.SelectiveDepth,
                        Score = completed.Score,
                        Nodes = completed.Nodes,
                        ElapsedMilliseconds = completed.ElapsedMilliseconds,
                        PrincipalVariation = completed.PrincipalVariation
                    });
                }

                if (Math.Abs(completed.Score) >= MateScore - MaximumPly)
                    break;
                if (!limits.Infinite && completed.ElapsedMilliseconds >= limits.SoftTimeMilliseconds)
                    break;
            }

            _clock.Stop();
            completed.Nodes = _nodes;
            completed.ElapsedMilliseconds = _clock.ElapsedMilliseconds;
            return completed;
        }

        private struct RootIteration
        {
            public Move BestMove;
            public int Score;
            public Move[] PrincipalVariation;
        }

        private RootIteration SearchRoot(Position position, int depth, int alpha, int beta, Move previousBest)
        {
            int originalAlpha = alpha;
            Move[] moves = _moveBuffers[0];
            int count = position.GenerateLegalMoves(moves);
            int orderedPrefix = StageHashMove(position, moves, count, 0, previousBest);
            _pvLength[0] = 0;

            Move bestMove = moves[0];
            int bestScore = -Infinity;
            int searchedMoves = 0;
            for (int i = 0; i < count; ++i)
            {
                PickNextMove(position, moves, i, count, 0, orderedPrefix);
                Move move = moves[i];
                _currentMoves[0] = move;
                UndoState undo = position.MakeMove(move);
                UpdateNnueAfterMove(position, undo, 0);
                _searchHistory.Add(position.Key);
                int score;
                if (searchedMoves == 0)
                {
                    score = -SearchNode(position, depth - 1, 1, -beta, -alpha, true);
                }
                else
                {
                    score = -SearchNode(position, depth - 1, 1, -alpha - 1, -alpha, true);
                    if (score > alpha && score < beta && !_stopped)
                        score = -SearchNode(position, depth - 1, 1, -beta, -alpha, true);
                }
                _searchHistory.RemoveAt(_searchHistory.Count - 1);
                position.UnmakeMove(undo);
                if (_stopped)
                    break;

                ++searchedMoves;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMove = move;
                }
                if (score > alpha)
                {
                    alpha = score;
                    SetPrincipalVariation(0, move);
                    if (alpha >= beta)
                        break;
                }
            }

            if (!_stopped)
            {
                byte bound = bestScore <= originalAlpha ? UpperBound : (bestScore >= beta ? LowerBound : ExactBound);
                Store(position.TranspositionKey, bestMove, depth, bestScore, bound, 0);
            }
            return new RootIteration
            {
                BestMove = bestMove,
                Score = bestScore,
                PrincipalVariation = CopyPrincipalVariation(0)
            };
        }

        private int SearchNode(Position position, int depth, int ply, int alpha, int beta, bool allowNullMove)
        {
            _pvLength[ply] = ply;
            if (ply > _selectiveDepth)
                _selectiveDepth = ply;
            int drawOrMateScore;
            if (TryScoreDrawOrMate(position, ply, out drawOrMateScore))
                return drawOrMateScore;
            if (ply >= MaximumPly - 1)
                return ScoreMaximumPlyPosition(position, ply);
            if (depth <= 0)
                return Quiescence(position, ply, alpha, beta);

            ++_nodes;
            if (ShouldStop())
                return 0;

            bool inCheck = position.IsInCheck(position.WhiteToMove);
            if (inCheck)
                ++depth;

            alpha = Math.Max(alpha, -MateScore + ply);
            beta = Math.Min(beta, MateScore - ply - 1);
            if (alpha >= beta)
                return alpha;

            bool principalVariationNode = beta - alpha > 1;
            int originalAlpha = alpha;
            Move ttMove = Move.None;
            int ttScore;
            if (Probe(position.TranspositionKey, depth, ply, alpha, beta, out ttMove, out ttScore))
                return ttScore;

            int staticEvaluation = inCheck ? 0 : EvaluatePosition(position, ply);
            if (!principalVariationNode && !inCheck && depth <= 4
                && staticEvaluation - 120 * depth >= beta
                && position.HasNonPawnMaterial(position.WhiteToMove)
                && Math.Abs(beta) < MateScore - MaximumPly)
            {
                return staticEvaluation;
            }
            if (allowNullMove && !principalVariationNode && !inCheck && depth >= 3 && staticEvaluation >= beta
                && position.HasNonPawnMaterial(position.WhiteToMove) && Math.Abs(beta) < MateScore - MaximumPly)
            {
                int reduction = 2 + depth / 5;
                NullUndoState nullUndo = position.MakeNullMove();
                _currentMoves[ply] = Move.None;
                CopyNnueAfterNullMove(ply);
                int nullScore = -SearchNode(position, depth - 1 - reduction, ply + 1, -beta, -beta + 1, false);
                position.UnmakeNullMove(nullUndo);
                if (_stopped)
                    return 0;
                if (nullScore >= beta)
                    return beta;
            }

            if (!principalVariationNode && !inCheck && depth >= 5
                && staticEvaluation >= beta - 180
                && Math.Abs(beta) < MateScore - MaximumPly)
            {
                int probabilityBeta = Math.Min(MateScore - MaximumPly, beta + 120);
                Move[] tacticalMoves = _moveBuffers[ply];
                int tacticalCount = position.GenerateLegalMoves(tacticalMoves, true);
                int tacticalPrefix = StageHashMove(position, tacticalMoves, tacticalCount, ply, ttMove);
                int searchedTactics = 0;
                for (int index = 0; index < tacticalCount && searchedTactics < 4; ++index)
                {
                    PickNextMove(position, tacticalMoves, index, tacticalCount, ply, tacticalPrefix);
                    Move move = tacticalMoves[index];
                    if (_exchangeScores[ply][index] < 0)
                        continue;

                    ++searchedTactics;
                    _currentMoves[ply] = move;
                    UndoState undo = position.MakeMove(move);
                    UpdateNnueAfterMove(position, undo, ply);
                    _searchHistory.Add(position.Key);
                    int probabilityScore = -SearchNode(
                        position,
                        depth - 4,
                        ply + 1,
                        -probabilityBeta,
                        -probabilityBeta + 1,
                        false);
                    _searchHistory.RemoveAt(_searchHistory.Count - 1);
                    position.UnmakeMove(undo);
                    if (_stopped)
                        return 0;
                    if (probabilityScore >= probabilityBeta)
                    {
                        Store(position.TranspositionKey, move, depth, probabilityScore, LowerBound, ply);
                        return probabilityScore;
                    }
                }
            }

            Move[] moves = _moveBuffers[ply];
            int count = position.GenerateLegalMoves(moves);
            if (count == 0)
                return inCheck ? -MateScore + ply : 0;
            int orderedPrefix = StageHashMove(position, moves, count, ply, ttMove);

            Move bestMove = Move.None;
            int bestScore = -Infinity;
            int searchedMoves = 0;
            int quietTriedCount = 0;
            Move[] quietTried = _quietMovesTried[ply];
            for (int i = 0; i < count; ++i)
            {
                PickNextMove(position, moves, i, count, ply, orderedPrefix);
                Move move = moves[i];
                bool quiet = move.IsQuiet;
                int exchangeScore = _exchangeScores[ply][i];
                if (!principalVariationNode && !inCheck && depth <= 2 && quiet && searchedMoves > 0
                    && staticEvaluation + 105 * depth <= alpha)
                    continue;
                if (!principalVariationNode && !inCheck && depth <= 2 && searchedMoves > 0 && move.IsCapture
                    && !move.IsPromotion && exchangeScore < -110 * depth)
                    continue;

                _currentMoves[ply] = move;
                UndoState undo = position.MakeMove(move);
                bool lateQuietReductionCandidate = searchedMoves > 0
                    && depth >= 3
                    && searchedMoves >= 3
                    && quiet
                    && !inCheck;
                bool givesCheck = lateQuietReductionCandidate
                    && position.IsInCheck(position.WhiteToMove);
                UpdateNnueAfterMove(position, undo, ply);
                _searchHistory.Add(position.Key);
                int nextDepth = depth - 1;
                int score;

                if (searchedMoves == 0)
                {
                    score = -SearchNode(position, nextDepth, ply + 1, -beta, -alpha, true);
                }
                else
                {
                    int reduction = 0;
                    if (lateQuietReductionCandidate && !givesCheck)
                    {
                        reduction = 1;
                        if (depth >= 6 && searchedMoves >= 8)
                            ++reduction;
                        if (move == _killers[ply, 0] || move == _killers[ply, 1])
                            --reduction;
                        if (reduction < 0) reduction = 0;
                        if (reduction > nextDepth - 1) reduction = nextDepth - 1;
                    }

                    score = -SearchNode(position, nextDepth - reduction, ply + 1, -alpha - 1, -alpha, true);
                    if (score > alpha && reduction > 0 && !_stopped)
                        score = -SearchNode(position, nextDepth, ply + 1, -alpha - 1, -alpha, true);
                    if (score > alpha && score < beta && !_stopped)
                        score = -SearchNode(position, nextDepth, ply + 1, -beta, -alpha, true);
                }

                _searchHistory.RemoveAt(_searchHistory.Count - 1);
                position.UnmakeMove(undo);
                if (_stopped)
                    return 0;

                ++searchedMoves;
                if (quiet)
                    quietTried[quietTriedCount++] = move;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMove = move;
                }
                if (score > alpha)
                {
                    alpha = score;
                    SetPrincipalVariation(ply, move);
                    if (alpha >= beta)
                    {
                        if (quiet)
                            RecordQuietCutoff(position, move, ply, depth, quietTried, quietTriedCount);
                        break;
                    }
                }
            }

            if (bestScore == -Infinity)
                bestScore = alpha;
            byte boundType = bestScore <= originalAlpha ? UpperBound : (bestScore >= beta ? LowerBound : ExactBound);
            Store(position.TranspositionKey, bestMove, depth, bestScore, boundType, ply);
            return bestScore;
        }

        private int Quiescence(Position position, int ply, int alpha, int beta)
        {
            _pvLength[ply] = ply;
            if (ply > _selectiveDepth)
                _selectiveDepth = ply;
            ++_nodes;
            int drawOrMateScore;
            if (TryScoreDrawOrMate(position, ply, out drawOrMateScore))
                return drawOrMateScore;
            if (ShouldStop())
                return 0;
            if (ply >= MaximumPly - 1)
                return ScoreMaximumPlyPosition(position, ply);

            int originalAlpha = alpha;
            Move ttMove;
            int ttScore;
            if (ProbeQuiescence(position.TranspositionKey, ply, alpha, beta, out ttMove, out ttScore))
                return ttScore;

            bool inCheck = position.IsInCheck(position.WhiteToMove);
            int standPat = inCheck ? -Infinity : EvaluatePosition(position, ply);
            if (!inCheck)
            {
                if (standPat >= beta)
                {
                    Store(position.TranspositionKey, Move.None, 0, standPat, LowerBound, ply);
                    return standPat;
                }
                if (standPat > alpha)
                    alpha = standPat;
            }

            Move[] moves = _moveBuffers[ply];
            int count = position.GenerateLegalMoves(moves, !inCheck);
            if (count == 0)
            {
                int terminalScore = inCheck ? -MateScore + ply : standPat;
                Store(position.TranspositionKey, Move.None, 0, terminalScore, ExactBound, ply);
                return terminalScore;
            }
            int orderedPrefix = StageHashMove(position, moves, count, ply, ttMove);
            Move bestMove = Move.None;

            for (int i = 0; i < count; ++i)
            {
                PickNextMove(position, moves, i, count, ply, orderedPrefix);
                Move move = moves[i];
                int exchangeScore = _exchangeScores[ply][i];
                if (!inCheck && !move.IsPromotion && standPat + CaptureValue(position, move) + 120 < alpha)
                    continue;

                _currentMoves[ply] = move;
                UndoState undo = position.MakeMove(move);
                bool negativeExchangePruningCandidate = !inCheck
                    && !move.IsPromotion
                    && exchangeScore < -80;
                if (negativeExchangePruningCandidate
                    && !position.IsInCheck(position.WhiteToMove))
                {
                    position.UnmakeMove(undo);
                    continue;
                }
                UpdateNnueAfterMove(position, undo, ply);
                _searchHistory.Add(position.Key);
                int score = -Quiescence(position, ply + 1, -beta, -alpha);
                _searchHistory.RemoveAt(_searchHistory.Count - 1);
                position.UnmakeMove(undo);
                if (_stopped)
                    return 0;
                if (score >= beta)
                {
                    Store(position.TranspositionKey, move, 0, score, LowerBound, ply);
                    return score;
                }
                if (score > alpha)
                {
                    alpha = score;
                    bestMove = move;
                    SetPrincipalVariation(ply, move);
                }
            }
            Store(position.TranspositionKey, bestMove, 0, alpha, alpha > originalAlpha ? ExactBound : UpperBound, ply);
            return alpha;
        }

        private void UpdateNnueAfterMove(Position childPosition, UndoState undo, int parentPly)
        {
            if (_nnueNetwork == null || _nnueBlendPercent == 0)
                return;
            _nnueNetwork.UpdateAccumulatorAfterMove(
                childPosition,
                undo,
                true,
                _nnueWhiteStack[parentPly],
                _nnueWhiteStack[parentPly + 1]);
            _nnueNetwork.UpdateAccumulatorAfterMove(
                childPosition,
                undo,
                false,
                _nnueBlackStack[parentPly],
                _nnueBlackStack[parentPly + 1]);
            if (_nnueNetwork.UsesIncrementalRelations)
            {
                _nnueRelationUndo[parentPly + 1] = undo;
                _nnueRelationValid[parentPly + 1] = false;
            }
        }

        private void CopyNnueAfterNullMove(int parentPly)
        {
            if (_nnueNetwork == null || _nnueBlendPercent == 0)
                return;
            _nnueNetwork.CopyAccumulator(_nnueWhiteStack[parentPly], _nnueWhiteStack[parentPly + 1]);
            _nnueNetwork.CopyAccumulator(_nnueBlackStack[parentPly], _nnueBlackStack[parentPly + 1]);
            if (_nnueNetwork.UsesIncrementalRelations)
            {
                if (_nnueRelationValid[parentPly])
                {
                    _nnueNetwork.CopyAccumulator(
                        _nnueWhiteRelationStack[parentPly],
                        _nnueWhiteRelationStack[parentPly + 1]);
                    _nnueNetwork.CopyAccumulator(
                        _nnueBlackRelationStack[parentPly],
                        _nnueBlackRelationStack[parentPly + 1]);
                    _nnueRelationValid[parentPly + 1] = true;
                }
                else
                {
                    _nnueRelationValid[parentPly + 1] = false;
                }
            }
        }

        private void EnsureNnueRelations(Position position, int ply)
        {
            if (_nnueRelationValid[ply])
                return;

            if (ply > 0 && _nnueRelationValid[ply - 1])
            {
                _nnueNetwork.UpdateRelationAccumulatorsAfterMove(
                    position,
                    _nnueRelationUndo[ply],
                    _nnueWhiteRelationStack[ply - 1],
                    _nnueBlackRelationStack[ply - 1],
                    _nnueWhiteRelationStack[ply],
                    _nnueBlackRelationStack[ply],
                    _nnueRelationBeforeScratch,
                    _nnueRelationAfterScratch,
                    _nnueBeforePieceScratch);
            }
            else
            {
                _nnueNetwork.RefreshRelationAccumulators(
                    position,
                    _nnueWhiteRelationStack[ply],
                    _nnueBlackRelationStack[ply],
                    _nnueRelationAfterScratch);
            }
            _nnueRelationValid[ply] = true;
        }

        internal int EvaluatePosition(Position position)
        {
            if (_nnueNetwork != null && _nnueBlendPercent != 0)
            {
                _nnueNetwork.RefreshAccumulator(position, true, _nnueWhiteStack[0]);
                _nnueNetwork.RefreshAccumulator(position, false, _nnueBlackStack[0]);
                if (_nnueNetwork.UsesIncrementalRelations)
                {
                    Array.Clear(_nnueRelationValid, 0, _nnueRelationValid.Length);
                    _nnueNetwork.RefreshRelationAccumulators(
                        position,
                        _nnueWhiteRelationStack[0],
                        _nnueBlackRelationStack[0],
                        _nnueRelationAfterScratch);
                    _nnueRelationValid[0] = true;
                }
            }
            return EvaluatePosition(position, 0);
        }

        private int EvaluatePosition(Position position, int ply)
        {
            int exactEndgameScore;
            if (EndgameBitbases.TryEvaluate(position, out exactEndgameScore))
                return exactEndgameScore;

            int index = (int)(position.Key & (ulong)(_evaluationCache.Length - 1));
            EvaluationEntry entry = _evaluationCache[index];
            if (entry.Valid && entry.Key == position.Key)
            {
                ++_evaluationCacheHits;
                return entry.Score;
            }

            int score;
            if (_nnueNetwork == null || _nnueBlendPercent == 0)
            {
                score = Evaluation.Evaluate(
                    position, _pawnCache, _passedPawnKingProximity);
            }
            else
            {
                if (_nnueNetwork.UsesIncrementalRelations)
                    EnsureNnueRelations(position, ply);
                int nnue = _nnueNetwork.UsesIncrementalRelations
                    ? _nnueNetwork.EvaluateAccumulators(
                        position.WhiteToMove,
                        _nnueWhiteStack[ply],
                        _nnueBlackStack[ply],
                        _nnueWhiteRelationStack[ply],
                        _nnueBlackRelationStack[ply],
                        _nnueDenseInputScratch,
                        _nnueDense1Scratch,
                        _nnueDense2Scratch)
                    : _nnueNetwork.EvaluateAccumulators(
                        position,
                        position.WhiteToMove,
                        _nnueWhiteStack[ply],
                        _nnueBlackStack[ply],
                        _nnueDenseInputScratch,
                        _nnueDense1Scratch,
                        _nnueDense2Scratch);
                if (_nnueResidualMode)
                {
                    score = Evaluation.Evaluate(
                            position, _pawnCache, _passedPawnKingProximity)
                        + nnue * _nnueBlendPercent / 100;
                }
                else if (_nnueBlendPercent == 100)
                {
                    score = nnue;
                }
                else
                {
                    score = BlendEvaluations(
                        Evaluation.Evaluate(
                            position, _pawnCache, _passedPawnKingProximity),
                        nnue);
                }
            }
            ++_evaluationCacheMisses;
            _evaluationCache[index] = new EvaluationEntry
            {
                Key = position.Key,
                Score = score,
                Valid = true
            };
            return score;
        }

        private int BlendEvaluations(int handcrafted, int nnue)
        {
            return (handcrafted * (100 - _nnueBlendPercent) + nnue * _nnueBlendPercent) / 100;
        }

        private bool IsDraw(Position position)
        {
            if (position.HalfmoveClock >= 100 || position.IsInsufficientMaterial())
                return true;

            int occurrences = 0;
            int earliest = Math.Max(0, _searchHistory.Count - 1 - position.HalfmoveClock);
            for (int i = _searchHistory.Count - 1; i >= earliest; --i)
            {
                if (_searchHistory[i] == position.Key && ++occurrences >= 3)
                    return true;
            }
            return false;
        }

        private bool TryScoreDrawOrMate(Position position, int ply, out int score)
        {
            score = 0;
            if (!IsDraw(position))
                return false;

            // Checkmate ends the game before a rule 50 claim, repetition, or
            // insufficient material draw can take effect. Legal move
            // generation is confined to the rare checked draw candidate.
            if (position.IsInCheck(position.WhiteToMove))
            {
                int count = position.GenerateLegalMoves(_moveBuffers[ply]);
                if (count == 0)
                    score = -MateScore + ply;
            }
            return true;
        }

        internal int DrawOrMateScoreForValidation(Position position, int ply)
        {
            if (position == null)
                throw new ArgumentNullException("position");
            if (ply < 0 || ply >= MaximumPly)
                throw new ArgumentOutOfRangeException("ply");
            int score;
            if (!TryScoreDrawOrMate(position, ply, out score))
                throw new InvalidOperationException("Position is not a draw or checkmate candidate");
            return score;
        }

        private int ScoreMaximumPlyPosition(Position position, int ply)
        {
            bool inCheck = position.IsInCheck(position.WhiteToMove);
            int count = position.GenerateLegalMoves(_moveBuffers[ply]);
            if (count == 0)
                return inCheck ? -MateScore + ply : 0;
            return EvaluatePosition(position, ply);
        }

        internal int MaximumPlyScoreForValidation(Position position)
        {
            if (position == null)
                throw new ArgumentNullException("position");
            return ScoreMaximumPlyPosition(position, MaximumPly - 1);
        }

        private void ScoreMoves(Position position, Move[] moves, int start, int count, int ply)
        {
            int[] scores = _moveScores[ply];
            int[] exchangeScores = _exchangeScores[ply];
            for (int i = start; i < count; ++i)
            {
                exchangeScores[i] = moves[i].IsCapture || moves[i].IsPromotion
                    ? StaticExchange.Evaluate(position, moves[i], _seeGains[ply])
                    : 0;
                scores[i] = ScoreMove(position, moves[i], ply, exchangeScores[i]);
            }
        }

        private int StageHashMove(Position position, Move[] moves, int count, int ply, Move hashMove)
        {
            if (hashMove.IsNone)
                return 0;
            int hashIndex = -1;
            for (int index = 0; index < count; ++index)
            {
                if (moves[index] == hashMove)
                {
                    hashIndex = index;
                    break;
                }
            }
            if (hashIndex < 0)
                return 0;

            for (int index = hashIndex; index > 0; --index)
                moves[index] = moves[index - 1];
            moves[0] = hashMove;
            _exchangeScores[ply][0] = hashMove.IsCapture || hashMove.IsPromotion
                ? StaticExchange.Evaluate(position, hashMove, _seeGains[ply])
                : 0;
            return 1;
        }

        private void PickNextMove(Position position, Move[] moves, int index, int count, int ply, int orderedPrefix)
        {
            if (index == orderedPrefix)
                ScoreMoves(position, moves, orderedPrefix, count, ply);
            if (index >= orderedPrefix)
                SelectNextMove(moves, index, count, ply);
        }

        private void SelectNextMove(Move[] moves, int index, int count, int ply)
        {
            int[] scores = _moveScores[ply];
            int bestIndex = index;
            int bestScore = scores[index];
            for (int candidate = index + 1; candidate < count; ++candidate)
            {
                if (scores[candidate] > bestScore)
                {
                    bestScore = scores[candidate];
                    bestIndex = candidate;
                }
            }
            if (bestIndex == index)
                return;

            // Move the winner to the front without disturbing equal-score order.
            // This yields the same deterministic sequence as the old stable full
            // sort, but leaves the unused tail unsorted after an early cutoff.
            int[] exchangeScores = _exchangeScores[ply];
            Move bestMove = moves[bestIndex];
            int bestExchangeScore = exchangeScores[bestIndex];
            for (int candidate = bestIndex; candidate > index; --candidate)
            {
                moves[candidate] = moves[candidate - 1];
                scores[candidate] = scores[candidate - 1];
                exchangeScores[candidate] = exchangeScores[candidate - 1];
            }
            moves[index] = bestMove;
            scores[index] = bestScore;
            exchangeScores[index] = bestExchangeScore;
        }

        private int ScoreMove(Position position, Move move, int ply, int exchangeScore)
        {
            if (move.IsCapture)
            {
                Piece attacker = position.PieceAt(move.From);
                Piece victim = (move.Flags & MoveFlags.EnPassant) != 0
                    ? (position.WhiteToMove ? Piece.BlackPawn : Piece.WhitePawn)
                    : position.PieceAt(move.To);
                int baseScore = exchangeScore >= 0 ? 1500000 : 900000;
                return baseScore + exchangeScore * 32
                    + PieceOrderingValue(victim) * 16 - PieceOrderingValue(attacker);
            }
            if (move.IsPromotion)
                return 1300000 + PieceOrderingValue(Pieces.PromotionPiece(position.WhiteToMove, move.PromotionType));
            if (move == _killers[ply, 0])
                return 1200000;
            if (move == _killers[ply, 1])
                return 1100000;
            if (ply > 0)
            {
                Move previous = _currentMoves[ply - 1];
                if (!previous.IsNone && move == _counterMoves[previous.From * 64 + previous.To])
                    return 1050000;
            }
            int color = position.WhiteToMove ? 0 : 1;
            return _historyHeuristic[color * 4096 + move.From * 64 + move.To];
        }

        private static int CaptureValue(Position position, Move move)
        {
            Piece victim = (move.Flags & MoveFlags.EnPassant) != 0
                ? (position.WhiteToMove ? Piece.BlackPawn : Piece.WhitePawn)
                : position.PieceAt(move.To);
            int value = PieceOrderingValue(victim);
            if (move.IsPromotion)
                value += PieceOrderingValue(Pieces.PromotionPiece(position.WhiteToMove, move.PromotionType)) - 100;
            return value;
        }

        private static int PieceOrderingValue(Piece piece)
        {
            return StaticExchange.Value(piece);
        }

        private void RecordQuietCutoff(
            Position position,
            Move move,
            int ply,
            int depth,
            Move[] quietTried,
            int quietTriedCount)
        {
            if (move != _killers[ply, 0])
            {
                _killers[ply, 1] = _killers[ply, 0];
                _killers[ply, 0] = move;
            }
            if (ply > 0)
            {
                Move previous = _currentMoves[ply - 1];
                if (!previous.IsNone)
                    _counterMoves[previous.From * 64 + previous.To] = move;
            }
            int bonus = Math.Min(2048, depth * depth * 32);
            UpdateQuietHistory(position.WhiteToMove, move, bonus);
            int malus = -bonus / 2;
            for (int i = 0; i < quietTriedCount - 1; ++i)
            {
                if (quietTried[i] != move)
                    UpdateQuietHistory(position.WhiteToMove, quietTried[i], malus);
            }
        }

        private void UpdateQuietHistory(bool sideToMove, Move move, int bonus)
        {
            int color = sideToMove ? 0 : 1;
            int index = color * 4096 + move.From * 64 + move.To;
            int current = _historyHeuristic[index];
            _historyHeuristic[index] = current + bonus - current * Math.Abs(bonus) / 16384;
        }

        private bool Probe(ulong key, int depth, int ply, int alpha, int beta, out Move move, out int score)
        {
            TranspositionEntry entry;
            move = Move.None;
            score = 0;
            if (!_transpositionTable.TryGet(key, out entry))
                return false;
            move = Move.FromData(entry.MoveData);
            if (entry.Depth < depth)
                return false;
            int storedScore = ScoreFromTable(entry.Score, ply);
            if (entry.Bound == ExactBound
                || (entry.Bound == LowerBound && storedScore >= beta)
                || (entry.Bound == UpperBound && storedScore <= alpha))
            {
                score = storedScore;
                return true;
            }
            return false;
        }

        private bool ProbeQuiescence(ulong key, int ply, int alpha, int beta, out Move move, out int score)
        {
            TranspositionEntry entry;
            move = Move.None;
            score = 0;
            if (!_transpositionTable.TryGet(key, out entry) || entry.Depth != 0)
                return false;
            move = Move.FromData(entry.MoveData);
            int storedScore = ScoreFromTable(entry.Score, ply);
            if (entry.Bound == ExactBound
                || (entry.Bound == LowerBound && storedScore >= beta)
                || (entry.Bound == UpperBound && storedScore <= alpha))
            {
                score = storedScore;
                return true;
            }
            return false;
        }

        private void Store(ulong key, Move move, int depth, int score, byte bound, int ply)
        {
            int tableScore = ScoreToTable(score, ply);
            if (tableScore > short.MaxValue) tableScore = short.MaxValue;
            if (tableScore < short.MinValue) tableScore = short.MinValue;
            _transpositionTable.Store(key, new TranspositionEntry
            {
                Key = key,
                MoveData = move.Data,
                Score = (short)tableScore,
                Depth = (short)depth,
                Bound = bound,
                Age = _age
            });
        }

        private static int ScoreToTable(int score, int ply)
        {
            if (score > MateScore - MaximumPly) return score + ply;
            if (score < -MateScore + MaximumPly) return score - ply;
            return score;
        }

        private static int ScoreFromTable(int score, int ply)
        {
            if (score > MateScore - MaximumPly) return score - ply;
            if (score < -MateScore + MaximumPly) return score + ply;
            return score;
        }

        private void SetPrincipalVariation(int ply, Move move)
        {
            _pvTable[ply, ply] = move;
            int childLength = ply + 1 < MaximumPly ? _pvLength[ply + 1] : ply + 1;
            for (int index = ply + 1; index < childLength; ++index)
                _pvTable[ply, index] = _pvTable[ply + 1, index];
            _pvLength[ply] = childLength;
        }

        private Move[] CopyPrincipalVariation(int ply)
        {
            int count = _pvLength[ply] - ply;
            if (count <= 0)
                return new Move[0];
            Move[] result = new Move[count];
            for (int i = 0; i < count; ++i)
                result[i] = _pvTable[ply, ply + i];
            return result;
        }

        private bool ShouldStop()
        {
            if (_stopped || _cancellationToken.IsCancellationRequested)
            {
                _stopped = true;
                return true;
            }
            if (_nodeLimit != 0UL && _nodes >= _nodeLimit)
            {
                _stopped = true;
                return true;
            }
            if ((_nodes & 1023UL) == 0UL && _clock.ElapsedMilliseconds >= _hardTimeMilliseconds)
            {
                _stopped = true;
                return true;
            }
            return false;
        }
    }
}
