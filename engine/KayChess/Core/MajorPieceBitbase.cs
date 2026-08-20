using System;

namespace KayChess.Core
{
    /// <summary>
    /// Exact king-and-queen/rook versus king win/draw and distance-to-mate
    /// bitbases. Colors are normalized to a generic strong and weak side.
    /// </summary>
    internal static class MajorPieceBitbase
    {
        private const int StateCount = 2 * 64 * 64 * 64;
        private const byte Unknown = 0;
        private const byte Win = 1;
        private const byte Invalid = 2;
        private const int ExactWinScore = 2000;
        private static readonly int[] RookFileDeltas = { 1, -1, 0, 0 };
        private static readonly int[] RookRankDeltas = { 0, 0, 1, -1 };
        private static readonly int[] QueenFileDeltas = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] QueenRankDeltas = { 0, 0, 1, -1, 1, -1, 1, -1 };
        private static readonly Lazy<Table> QueenTable = new Lazy<Table>(
            delegate { return new Table(true); });
        private static readonly Lazy<Table> RookTable = new Lazy<Table>(
            delegate { return new Table(false); });

        internal static void EnsureInitialized()
        {
            Table unusedQueen = QueenTable.Value;
            Table unusedRook = RookTable.Value;
        }

        internal static bool TryEvaluate(Position position, out int score)
        {
            score = 0;
            int strongKing;
            int weakKing;
            int majorPiece;
            bool strongSideWhite;
            bool strongToMove;
            bool queen;
            if (!TryCanonicalize(
                position,
                out strongKing,
                out weakKing,
                out majorPiece,
                out strongSideWhite,
                out strongToMove,
                out queen))
            {
                return false;
            }

            int index = Index(strongKing, majorPiece, weakKing, strongToMove);
            Table table = queen ? QueenTable.Value : RookTable.Value;
            if (table.Outcomes[index] == Invalid)
                return false;
            if (table.Outcomes[index] != Win)
                return true;

            int distance = table.Distances[index];
            int strongScore = ExactWinScore - Math.Min(distance, 256);
            score = position.WhiteToMove == strongSideWhite ? strongScore : -strongScore;
            return true;
        }

        private static bool TryCanonicalize(
            Position position,
            out int strongKing,
            out int weakKing,
            out int majorPiece,
            out bool strongSideWhite,
            out bool strongToMove,
            out bool queen)
        {
            strongKing = weakKing = majorPiece = -1;
            strongSideWhite = strongToMove = queen = false;
            ulong whiteKing = position.PieceBitboard(Piece.WhiteKing);
            ulong blackKing = position.PieceBitboard(Piece.BlackKing);
            ulong whiteQueens = position.PieceBitboard(Piece.WhiteQueen);
            ulong blackQueens = position.PieceBitboard(Piece.BlackQueen);
            ulong whiteRooks = position.PieceBitboard(Piece.WhiteRook);
            ulong blackRooks = position.PieceBitboard(Piece.BlackRook);
            ulong majorPieces = whiteQueens | blackQueens | whiteRooks | blackRooks;
            if (Bitboards.PopCount(whiteKing) != 1
                || Bitboards.PopCount(blackKing) != 1
                || Bitboards.PopCount(majorPieces) != 1
                || position.Occupied() != (whiteKing | blackKing | majorPieces))
            {
                return false;
            }

            bool whiteMajor = (majorPieces & (whiteQueens | whiteRooks)) != 0UL;
            strongSideWhite = whiteMajor;
            strongKing = Bitboards.LeastSignificantBit(whiteMajor ? whiteKing : blackKing);
            weakKing = Bitboards.LeastSignificantBit(whiteMajor ? blackKing : whiteKing);
            majorPiece = Bitboards.LeastSignificantBit(majorPieces);
            strongToMove = position.WhiteToMove == strongSideWhite;
            queen = (majorPieces & (whiteQueens | blackQueens)) != 0UL;
            return true;
        }

        private static int Index(int strongKing, int majorPiece, int weakKing, bool strongToMove)
        {
            int side = strongToMove ? 0 : 1;
            return (((side * 64 + strongKing) * 64 + majorPiece) * 64) + weakKing;
        }

        private static void Decode(
            int index,
            out int strongKing,
            out int majorPiece,
            out int weakKing,
            out bool strongToMove)
        {
            weakKing = index & 63;
            index >>= 6;
            majorPiece = index & 63;
            index >>= 6;
            strongKing = index & 63;
            index >>= 6;
            strongToMove = index == 0;
        }

        private static bool KingsAdjacent(int first, int second)
        {
            return Math.Abs(Board.FileOf(first) - Board.FileOf(second)) <= 1
                && Math.Abs(Board.RankOf(first) - Board.RankOf(second)) <= 1;
        }

        private static bool IsLegalState(
            int strongKing,
            int weakKing,
            int majorPiece,
            bool strongToMove,
            bool queen)
        {
            if (strongKing == weakKing || strongKing == majorPiece || weakKing == majorPiece)
                return false;
            if (KingsAdjacent(strongKing, weakKing))
                return false;
            // If the strong side is to move, the weak side just moved and
            // therefore cannot already have left its king in check.
            return !strongToMove || !MajorAttacks(majorPiece, weakKing, strongKing, queen);
        }

        private static bool MajorAttacks(int pieceSquare, int targetSquare, int blockerSquare, bool queen)
        {
            int fileDelta = Board.FileOf(targetSquare) - Board.FileOf(pieceSquare);
            int rankDelta = Board.RankOf(targetSquare) - Board.RankOf(pieceSquare);
            int fileStep;
            int rankStep;
            if (fileDelta == 0)
            {
                fileStep = 0;
                rankStep = Math.Sign(rankDelta);
            }
            else if (rankDelta == 0)
            {
                fileStep = Math.Sign(fileDelta);
                rankStep = 0;
            }
            else if (queen && Math.Abs(fileDelta) == Math.Abs(rankDelta))
            {
                fileStep = Math.Sign(fileDelta);
                rankStep = Math.Sign(rankDelta);
            }
            else
            {
                return false;
            }

            int file = Board.FileOf(pieceSquare) + fileStep;
            int rank = Board.RankOf(pieceSquare) + rankStep;
            while (file != Board.FileOf(targetSquare) || rank != Board.RankOf(targetSquare))
            {
                if (rank * 8 + file == blockerSquare)
                    return false;
                file += fileStep;
                rank += rankStep;
            }
            return true;
        }

        private sealed class Table
        {
            internal readonly byte[] Outcomes = new byte[StateCount];
            internal readonly byte[] Distances = new byte[StateCount];
            private readonly bool _queen;

            internal Table(bool queen)
            {
                _queen = queen;
                Build();
            }

            private void Build()
            {
                byte[] remainingMoves = new byte[StateCount];
                byte[] longestWinningChild = new byte[StateCount];
                WinHeap heap = new WinHeap(StateCount);
                for (int side = 0; side < 2; ++side)
                {
                    bool strongToMove = side == 0;
                    for (int strongKing = 0; strongKing < 64; ++strongKing)
                    {
                        for (int majorPiece = 0; majorPiece < 64; ++majorPiece)
                        {
                            for (int weakKing = 0; weakKing < 64; ++weakKing)
                            {
                                int index = Index(strongKing, majorPiece, weakKing, strongToMove);
                                if (!IsLegalState(
                                    strongKing, weakKing, majorPiece, strongToMove, _queen))
                                {
                                    Outcomes[index] = Invalid;
                                    continue;
                                }
                                if (strongToMove)
                                    continue;

                                int legalMoves = CountWeakMoves(strongKing, weakKing, majorPiece);
                                remainingMoves[index] = (byte)legalMoves;
                                if (legalMoves == 0
                                    && MajorAttacks(majorPiece, weakKing, strongKing, _queen))
                                {
                                    MarkWin(index, 0, heap);
                                }
                            }
                        }
                    }
                }

                int state;
                byte childDistance;
                while (heap.TryPop(out state, out childDistance))
                {
                    int strongKing;
                    int majorPiece;
                    int weakKing;
                    bool strongToMove;
                    Decode(state, out strongKing, out majorPiece, out weakKing, out strongToMove);
                    if (strongToMove)
                    {
                        PropagateWeakPredecessors(
                            strongKing,
                            weakKing,
                            majorPiece,
                            childDistance,
                            remainingMoves,
                            longestWinningChild,
                            heap);
                    }
                    else
                    {
                        PropagateStrongKingPredecessors(
                            strongKing, weakKing, majorPiece, childDistance, heap);
                        PropagateMajorPiecePredecessors(
                            strongKing, weakKing, majorPiece, childDistance, heap);
                    }
                }
            }

            private int CountWeakMoves(int strongKing, int weakKing, int majorPiece)
            {
                int count = 0;
                int weakFile = Board.FileOf(weakKing);
                int weakRank = Board.RankOf(weakKing);
                for (int rankDelta = -1; rankDelta <= 1; ++rankDelta)
                {
                    for (int fileDelta = -1; fileDelta <= 1; ++fileDelta)
                    {
                        if (fileDelta == 0 && rankDelta == 0)
                            continue;
                        int file = weakFile + fileDelta;
                        int rank = weakRank + rankDelta;
                        if (!Board.OnBoard(file, rank))
                            continue;
                        int destination = rank * 8 + file;
                        if (destination == strongKing || KingsAdjacent(destination, strongKing))
                            continue;
                        if (destination != majorPiece
                            && MajorAttacks(majorPiece, destination, strongKing, _queen))
                        {
                            continue;
                        }
                        // Capturing an unprotected major piece is a legal move to
                        // an external drawn K versus K state, so it remains in the
                        // move count and can never be retrograded as a win.
                        ++count;
                    }
                }
                return count;
            }

            private void PropagateWeakPredecessors(
                int strongKing,
                int weakKing,
                int majorPiece,
                byte childDistance,
                byte[] remainingMoves,
                byte[] longestWinningChild,
                WinHeap heap)
            {
                int weakFile = Board.FileOf(weakKing);
                int weakRank = Board.RankOf(weakKing);
                for (int rankDelta = -1; rankDelta <= 1; ++rankDelta)
                {
                    for (int fileDelta = -1; fileDelta <= 1; ++fileDelta)
                    {
                        if (fileDelta == 0 && rankDelta == 0)
                            continue;
                        int file = weakFile + fileDelta;
                        int rank = weakRank + rankDelta;
                        if (!Board.OnBoard(file, rank))
                            continue;
                        int previousWeakKing = rank * 8 + file;
                        if (!IsLegalState(
                            strongKing, previousWeakKing, majorPiece, false, _queen))
                        {
                            continue;
                        }
                        UpdatePredecessor(
                            Index(strongKing, majorPiece, previousWeakKing, false),
                            false,
                            childDistance,
                            remainingMoves,
                            longestWinningChild,
                            heap);
                    }
                }
            }

            private void PropagateStrongKingPredecessors(
                int strongKing,
                int weakKing,
                int majorPiece,
                byte childDistance,
                WinHeap heap)
            {
                int strongFile = Board.FileOf(strongKing);
                int strongRank = Board.RankOf(strongKing);
                for (int rankDelta = -1; rankDelta <= 1; ++rankDelta)
                {
                    for (int fileDelta = -1; fileDelta <= 1; ++fileDelta)
                    {
                        if (fileDelta == 0 && rankDelta == 0)
                            continue;
                        int file = strongFile + fileDelta;
                        int rank = strongRank + rankDelta;
                        if (!Board.OnBoard(file, rank))
                            continue;
                        int previousStrongKing = rank * 8 + file;
                        if (!IsLegalState(
                            previousStrongKing, weakKing, majorPiece, true, _queen))
                        {
                            continue;
                        }
                        MarkStrongPredecessor(
                            Index(previousStrongKing, majorPiece, weakKing, true),
                            childDistance,
                            heap);
                    }
                }
            }

            private void PropagateMajorPiecePredecessors(
                int strongKing,
                int weakKing,
                int majorPiece,
                byte childDistance,
                WinHeap heap)
            {
                int[] fileDeltas = _queen ? QueenFileDeltas : RookFileDeltas;
                int[] rankDeltas = _queen ? QueenRankDeltas : RookRankDeltas;
                for (int direction = 0; direction < fileDeltas.Length; ++direction)
                {
                    int file = Board.FileOf(majorPiece) + fileDeltas[direction];
                    int rank = Board.RankOf(majorPiece) + rankDeltas[direction];
                    while (Board.OnBoard(file, rank))
                    {
                        int previousMajorPiece = rank * 8 + file;
                        if (previousMajorPiece == strongKing || previousMajorPiece == weakKing)
                            break;
                        if (IsLegalState(
                            strongKing, weakKing, previousMajorPiece, true, _queen))
                        {
                            MarkStrongPredecessor(
                                Index(strongKing, previousMajorPiece, weakKing, true),
                                childDistance,
                                heap);
                        }
                        file += fileDeltas[direction];
                        rank += rankDeltas[direction];
                    }
                }
            }

            private void MarkStrongPredecessor(int predecessor, byte childDistance, WinHeap heap)
            {
                if (Outcomes[predecessor] == Unknown)
                    MarkWin(predecessor, childDistance + 1, heap);
            }

            private void UpdatePredecessor(
                int predecessor,
                bool strongSideToMove,
                byte childDistance,
                byte[] remainingMoves,
                byte[] longestWinningChild,
                WinHeap heap)
            {
                if (Outcomes[predecessor] != Unknown)
                    return;
                int nextDistance = childDistance + 1;
                if (strongSideToMove)
                {
                    MarkWin(predecessor, nextDistance, heap);
                    return;
                }
                if (remainingMoves[predecessor] == 0)
                    return;
                --remainingMoves[predecessor];
                if (nextDistance > longestWinningChild[predecessor])
                    longestWinningChild[predecessor] = (byte)nextDistance;
                if (remainingMoves[predecessor] == 0)
                    MarkWin(predecessor, longestWinningChild[predecessor], heap);
            }

            private void MarkWin(int index, int distance, WinHeap heap)
            {
                Outcomes[index] = Win;
                Distances[index] = (byte)Math.Min(byte.MaxValue, distance);
                heap.Push(index, Distances[index]);
            }
        }

        private sealed class WinHeap
        {
            private readonly int[] _states;
            private readonly byte[] _distances;
            private int _count;

            internal WinHeap(int capacity)
            {
                _states = new int[capacity];
                _distances = new byte[capacity];
            }

            internal void Push(int state, byte distance)
            {
                int index = _count++;
                while (index > 0)
                {
                    int parent = (index - 1) >> 1;
                    if (!ComesBefore(distance, state, _distances[parent], _states[parent]))
                        break;
                    _states[index] = _states[parent];
                    _distances[index] = _distances[parent];
                    index = parent;
                }
                _states[index] = state;
                _distances[index] = distance;
            }

            internal bool TryPop(out int state, out byte distance)
            {
                if (_count == 0)
                {
                    state = 0;
                    distance = 0;
                    return false;
                }
                state = _states[0];
                distance = _distances[0];
                --_count;
                if (_count == 0)
                    return true;

                int tailState = _states[_count];
                byte tailDistance = _distances[_count];
                int index = 0;
                while (true)
                {
                    int left = index * 2 + 1;
                    if (left >= _count)
                        break;
                    int right = left + 1;
                    int child = right < _count
                        && ComesBefore(_distances[right], _states[right], _distances[left], _states[left])
                        ? right
                        : left;
                    if (!ComesBefore(_distances[child], _states[child], tailDistance, tailState))
                        break;
                    _states[index] = _states[child];
                    _distances[index] = _distances[child];
                    index = child;
                }
                _states[index] = tailState;
                _distances[index] = tailDistance;
                return true;
            }

            private static bool ComesBefore(byte leftDistance, int leftState, byte rightDistance, int rightState)
            {
                return leftDistance < rightDistance
                    || (leftDistance == rightDistance && leftState < rightState);
            }
        }
    }
}
