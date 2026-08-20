using System;

namespace KayChess.Core
{
    /// <summary>
    /// Exact king-and-pawn versus king win/draw bitbase. Black-pawn positions
    /// are mirrored into the canonical white-pawn orientation. The table is
    /// generated lazily, so normal middlegame startup does not pay its cost.
    /// </summary>
    internal static class KpkBitbase
    {
        private const int PawnSquareCount = 48;
        private const int StateCount = 2 * PawnSquareCount * 64 * 64;
        private const byte Unknown = 0;
        private const byte Win = 1;
        private const byte Invalid = 2;
        private const int ExactWinScore = 700;
        private static readonly Lazy<Table> LazyTable = new Lazy<Table>(delegate { return new Table(); });

        internal static void EnsureInitialized()
        {
            Table unused = LazyTable.Value;
        }

        internal static bool TryEvaluate(Position position, out int score)
        {
            score = 0;
            int strongKing;
            int weakKing;
            int pawn;
            bool strongSideWhite;
            bool canonicalWhiteToMove;
            if (!TryCanonicalize(
                position,
                out strongKing,
                out weakKing,
                out pawn,
                out strongSideWhite,
                out canonicalWhiteToMove))
            {
                return false;
            }

            int index = Index(strongKing, weakKing, pawn, canonicalWhiteToMove);
            Table table = LazyTable.Value;
            if (table.Outcomes[index] == Invalid)
                return false;
            if (table.Outcomes[index] != Win)
                return true;

            int distance = table.Distances[index];
            int strongScore = ExactWinScore - Math.Min(distance, 128);
            score = position.WhiteToMove == strongSideWhite ? strongScore : -strongScore;
            return true;
        }

        private static bool TryCanonicalize(
            Position position,
            out int strongKing,
            out int weakKing,
            out int pawn,
            out bool strongSideWhite,
            out bool canonicalWhiteToMove)
        {
            strongKing = weakKing = pawn = -1;
            strongSideWhite = true;
            canonicalWhiteToMove = true;

            ulong whitePawns = position.PieceBitboard(Piece.WhitePawn);
            ulong blackPawns = position.PieceBitboard(Piece.BlackPawn);
            ulong pawns = whitePawns | blackPawns;
            ulong whiteKing = position.PieceBitboard(Piece.WhiteKing);
            ulong blackKing = position.PieceBitboard(Piece.BlackKing);
            if (Bitboards.PopCount(pawns) != 1
                || Bitboards.PopCount(whiteKing) != 1
                || Bitboards.PopCount(blackKing) != 1
                || position.Occupied() != (pawns | whiteKing | blackKing))
            {
                return false;
            }

            if (whitePawns != 0UL)
            {
                strongKing = Bitboards.LeastSignificantBit(whiteKing);
                weakKing = Bitboards.LeastSignificantBit(blackKing);
                pawn = Bitboards.LeastSignificantBit(whitePawns);
                strongSideWhite = true;
                canonicalWhiteToMove = position.WhiteToMove;
            }
            else
            {
                strongKing = MirrorVertically(Bitboards.LeastSignificantBit(blackKing));
                weakKing = MirrorVertically(Bitboards.LeastSignificantBit(whiteKing));
                pawn = MirrorVertically(Bitboards.LeastSignificantBit(blackPawns));
                strongSideWhite = false;
                canonicalWhiteToMove = !position.WhiteToMove;
            }

            int pawnRank = Board.RankOf(pawn);
            return pawnRank >= 1 && pawnRank <= 6;
        }

        private static int MirrorVertically(int square)
        {
            return square ^ 56;
        }

        private static int Index(int strongKing, int weakKing, int pawn, bool whiteToMove)
        {
            int pawnSlot = (Board.RankOf(pawn) - 1) * 8 + Board.FileOf(pawn);
            int side = whiteToMove ? 0 : 1;
            return (((side * PawnSquareCount + pawnSlot) * 64 + strongKing) * 64) + weakKing;
        }

        private static bool KingsAdjacent(int first, int second)
        {
            return Math.Abs(Board.FileOf(first) - Board.FileOf(second)) <= 1
                && Math.Abs(Board.RankOf(first) - Board.RankOf(second)) <= 1;
        }

        private static bool PawnAttacks(int pawn, int square)
        {
            int rankDifference = Board.RankOf(square) - Board.RankOf(pawn);
            int fileDifference = Math.Abs(Board.FileOf(square) - Board.FileOf(pawn));
            return rankDifference == 1 && fileDifference == 1;
        }

        private static bool IsLegalState(int strongKing, int weakKing, int pawn, bool whiteToMove)
        {
            if (strongKing == weakKing || strongKing == pawn || weakKing == pawn)
                return false;
            if (KingsAdjacent(strongKing, weakKing))
                return false;
            // If White is to move, Black just moved and therefore cannot already
            // have left its king attacked by the pawn.
            return !whiteToMove || !PawnAttacks(pawn, weakKing);
        }

        private sealed class Table
        {
            internal readonly byte[] Outcomes;
            internal readonly ushort[] Distances;

            internal Table()
            {
                Outcomes = new byte[StateCount];
                Distances = new ushort[StateCount];
                Build();
            }

            private void Build()
            {
                ushort[] remainingMoves = new ushort[StateCount];
                ushort[] longestWinningChild = new ushort[StateCount];
                WinHeap heap = new WinHeap(StateCount);
                for (int side = 0; side < 2; ++side)
                {
                    bool whiteToMove = side == 0;
                    for (int pawnRank = 1; pawnRank <= 6; ++pawnRank)
                    {
                        for (int pawnFile = 0; pawnFile < 8; ++pawnFile)
                        {
                            int pawn = pawnRank * 8 + pawnFile;
                            for (int strongKing = 0; strongKing < 64; ++strongKing)
                            {
                                for (int weakKing = 0; weakKing < 64; ++weakKing)
                                {
                                    int index = Index(strongKing, weakKing, pawn, whiteToMove);
                                    if (!IsLegalState(strongKing, weakKing, pawn, whiteToMove))
                                    {
                                        Outcomes[index] = Invalid;
                                        continue;
                                    }

                                    if (whiteToMove)
                                    {
                                        if (HasWinningPromotion(strongKing, weakKing, pawn))
                                            MarkWin(index, 1, heap);
                                    }
                                    else
                                    {
                                        int legalMoves = CountWeakSideMoves(strongKing, weakKing, pawn);
                                        remainingMoves[index] = (ushort)legalMoves;
                                        if (legalMoves == 0 && PawnAttacks(pawn, weakKing))
                                            MarkWin(index, 0, heap);
                                    }
                                }
                            }
                        }
                    }
                }

                int state;
                ushort childDistance;
                while (heap.TryPop(out state, out childDistance))
                {
                    int strongKing;
                    int weakKing;
                    int pawn;
                    bool whiteToMove;
                    Decode(state, out strongKing, out weakKing, out pawn, out whiteToMove);
                    PropagateToPredecessors(
                        strongKing,
                        weakKing,
                        pawn,
                        whiteToMove,
                        childDistance,
                        remainingMoves,
                        longestWinningChild,
                        heap);
                }
            }

            private void MarkWin(int index, int distance, WinHeap heap)
            {
                Outcomes[index] = Win;
                Distances[index] = (ushort)Math.Min(ushort.MaxValue, distance);
                heap.Push(index, Distances[index]);
            }

            private void PropagateToPredecessors(
                int strongKing,
                int weakKing,
                int pawn,
                bool whiteToMove,
                ushort childDistance,
                ushort[] remainingMoves,
                ushort[] longestWinningChild,
                WinHeap heap)
            {
                if (whiteToMove)
                {
                    // The child has White to move, so every predecessor is a
                    // legal move by the defending king.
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
                            if (!IsLegalState(strongKing, previousWeakKing, pawn, false))
                                continue;
                            UpdatePredecessor(
                                Index(strongKing, previousWeakKing, pawn, false),
                                false,
                                childDistance,
                                remainingMoves,
                                longestWinningChild,
                                heap);
                        }
                    }
                    return;
                }

                // The child has Black to move, so predecessors are legal white
                // king moves or one/two-square pawn pushes.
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
                        if (!IsLegalState(previousStrongKing, weakKing, pawn, true))
                            continue;
                        UpdatePredecessor(
                            Index(previousStrongKing, weakKing, pawn, true),
                            true,
                            childDistance,
                            remainingMoves,
                            longestWinningChild,
                            heap);
                    }
                }

                int pawnRank = Board.RankOf(pawn);
                if (pawnRank > 1)
                {
                    int previousPawn = pawn - 8;
                    if (previousPawn != strongKing && previousPawn != weakKing
                        && IsLegalState(strongKing, weakKing, previousPawn, true))
                    {
                        UpdatePredecessor(
                            Index(strongKing, weakKing, previousPawn, true),
                            true,
                            childDistance,
                            remainingMoves,
                            longestWinningChild,
                            heap);
                    }
                }

                if (pawnRank == 3)
                {
                    int previousPawn = pawn - 16;
                    int intermediate = pawn - 8;
                    if (previousPawn != strongKing && previousPawn != weakKing
                        && intermediate != strongKing && intermediate != weakKing
                        && IsLegalState(strongKing, weakKing, previousPawn, true))
                    {
                        UpdatePredecessor(
                            Index(strongKing, weakKing, previousPawn, true),
                            true,
                            childDistance,
                            remainingMoves,
                            longestWinningChild,
                            heap);
                    }
                }
            }

            private void UpdatePredecessor(
                int predecessor,
                bool strongSideToMove,
                ushort childDistance,
                ushort[] remainingMoves,
                ushort[] longestWinningChild,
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
                    longestWinningChild[predecessor] = (ushort)nextDistance;
                if (remainingMoves[predecessor] == 0)
                    MarkWin(predecessor, longestWinningChild[predecessor], heap);
            }
        }

        private static void Decode(
            int index,
            out int strongKing,
            out int weakKing,
            out int pawn,
            out bool whiteToMove)
        {
            weakKing = index & 63;
            index >>= 6;
            strongKing = index & 63;
            index >>= 6;
            int pawnSlot = index % PawnSquareCount;
            whiteToMove = index / PawnSquareCount == 0;
            pawn = ((pawnSlot / 8) + 1) * 8 + pawnSlot % 8;
        }

        private static bool HasWinningPromotion(int strongKing, int weakKing, int pawn)
        {
            if (Board.RankOf(pawn) != 6)
                return false;
            int promotionSquare = pawn + 8;
            return promotionSquare != strongKing
                && promotionSquare != weakKing
                && PromotionWins(strongKing, weakKing, promotionSquare);
        }

        private static int CountWeakSideMoves(int strongKing, int weakKing, int pawn)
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
                    if (destination != pawn && PawnAttacks(pawn, destination))
                        continue;
                    ++count;
                }
            }
            return count;
        }

        private sealed class WinHeap
        {
            private readonly int[] _states;
            private readonly ushort[] _distances;
            private int _count;

            internal WinHeap(int capacity)
            {
                _states = new int[capacity];
                _distances = new ushort[capacity];
            }

            internal void Push(int state, ushort distance)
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

            internal bool TryPop(out int state, out ushort distance)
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
                ushort tailDistance = _distances[_count];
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

            private static bool ComesBefore(ushort leftDistance, int leftState, ushort rightDistance, int rightState)
            {
                return leftDistance < rightDistance
                    || (leftDistance == rightDistance && leftState < rightState);
            }
        }

        private static bool PromotionWins(int strongKing, int weakKing, int promotionSquare)
        {
            return MajorPiecePositionWins(strongKing, weakKing, promotionSquare, true)
                || MajorPiecePositionWins(strongKing, weakKing, promotionSquare, false);
        }

        private static bool MajorPiecePositionWins(
            int strongKing,
            int weakKing,
            int pieceSquare,
            bool queen)
        {
            int legalMoves = 0;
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
                    if (destination == pieceSquare)
                        return false;
                    if (MajorPieceAttacks(pieceSquare, destination, strongKing, queen))
                        continue;
                    ++legalMoves;
                }
            }

            bool inCheck = MajorPieceAttacks(pieceSquare, weakKing, strongKing, queen);
            return legalMoves != 0 || inCheck;
        }

        private static bool MajorPieceAttacks(int pieceSquare, int targetSquare, int blockerSquare, bool queen)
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
    }
}
