using System;

namespace KayChess.Core
{
    /// <summary>
    /// Original tapered handcrafted evaluator. Scores are centipawns from the
    /// side-to-move perspective and blend middlegame structure with endgame activity.
    /// </summary>
    public static class Evaluation
    {
        private static readonly int[] MiddlegameMaterial = { 100, 325, 338, 510, 995, 0 };
        private static readonly int[] EndgameMaterial = { 120, 310, 330, 535, 955, 0 };
        private static readonly int[] PhaseWeight = { 0, 1, 1, 2, 4, 0 };
        private static readonly ulong[] FileMasks = BuildFileMasks();
        private static readonly ulong[] AdjacentFileMasks = BuildAdjacentFileMasks();
        private static readonly ulong[,] PassedPawnMasks = BuildPassedPawnMasks();
        private static readonly byte[] PassedPawnKingProximityTable =
            BuildPassedPawnKingProximityTable();
        private static readonly ulong[] PawnSupportMasks = BuildPawnSupportMasks();
        private static readonly int[,] BaseMiddlegame = BuildBaseScores(true);
        private static readonly int[,] BaseEndgame = BuildBaseScores(false);

        internal struct PawnTerms
        {
            public int WhiteMg;
            public int WhiteEg;
            public int BlackMg;
            public int BlackEg;
            public ulong WhitePassedPawns;
            public ulong BlackPassedPawns;
        }

        internal sealed class PawnCache
        {
            private struct Entry
            {
                public ulong WhitePawns;
                public ulong BlackPawns;
                public PawnTerms Terms;
                public bool Valid;
            }

            private readonly Entry[] _entries = new Entry[1 << 14];

            public ulong Hits { get; private set; }
            public ulong Misses { get; private set; }

            public void Clear()
            {
                Array.Clear(_entries, 0, _entries.Length);
                ResetStatistics();
            }

            public void ResetStatistics()
            {
                Hits = 0UL;
                Misses = 0UL;
            }

            private static ulong RotateLeft(ulong value, int shift)
            {
                return (value << shift) | (value >> (64 - shift));
            }

            internal PawnTerms Get(ulong whitePawns, ulong blackPawns)
            {
                ulong mixed = whitePawns ^ RotateLeft(blackPawns, 23) ^ (whitePawns >> 17);
                int index = (int)((mixed ^ (mixed >> 32)) & (ulong)(_entries.Length - 1));
                Entry entry = _entries[index];
                if (entry.Valid && entry.WhitePawns == whitePawns && entry.BlackPawns == blackPawns)
                {
                    ++Hits;
                    return entry.Terms;
                }

                PawnTerms terms = ComputePawnTerms(whitePawns, blackPawns);
                ++Misses;
                _entries[index] = new Entry
                {
                    WhitePawns = whitePawns,
                    BlackPawns = blackPawns,
                    Terms = terms,
                    Valid = true
                };
                return terms;
            }
        }

        public static int Evaluate(Position position)
        {
            return Evaluate(position, null, true);
        }

        internal static int Evaluate(Position position, PawnCache pawnCache)
        {
            return Evaluate(position, pawnCache, true);
        }

        internal static int Evaluate(
            Position position,
            PawnCache pawnCache,
            bool passedPawnKingProximity)
        {
            int exactEndgameScore;
            if (EndgameBitbases.TryEvaluate(position, out exactEndgameScore))
                return exactEndgameScore;

            int whiteMg = 0;
            int whiteEg = 0;
            int blackMg = 0;
            int blackEg = 0;
            int phase = 0;

            EvaluateSide(position, true, ref whiteMg, ref whiteEg, ref phase);
            EvaluateSide(position, false, ref blackMg, ref blackEg, ref phase);

            ulong whitePawns = position.PieceBitboard(Piece.WhitePawn);
            ulong blackPawns = position.PieceBitboard(Piece.BlackPawn);
            PawnTerms pawnTerms = pawnCache == null
                ? ComputePawnTerms(whitePawns, blackPawns)
                : pawnCache.Get(whitePawns, blackPawns);
            whiteMg += pawnTerms.WhiteMg;
            whiteEg += pawnTerms.WhiteEg;
            blackMg += pawnTerms.BlackMg;
            blackEg += pawnTerms.BlackEg;
            if (passedPawnKingProximity)
            {
                whiteEg += PassedPawnKingProximity(
                    position, true, pawnTerms.WhitePassedPawns);
                blackEg += PassedPawnKingProximity(
                    position, false, pawnTerms.BlackPassedPawns);
            }

            int middlegame = whiteMg - blackMg;
            int endgame = whiteEg - blackEg;
            int boundedPhase = phase > 24 ? 24 : phase;
            int score = (middlegame * boundedPhase + endgame * (24 - boundedPhase)) / 24;
            score += BareKingMopUp(position);
            score += position.WhiteToMove ? 10 : -10;
            return position.WhiteToMove ? score : -score;
        }

        private static int BareKingMopUp(Position position)
        {
            ulong whiteKing = position.PieceBitboard(Piece.WhiteKing);
            ulong blackKing = position.PieceBitboard(Piece.BlackKing);
            if (whiteKing == 0UL || blackKing == 0UL)
                return 0;

            ulong whiteOther = position.Occupied(true) & ~whiteKing;
            ulong blackOther = position.Occupied(false) & ~blackKing;
            if (blackOther == 0UL && HasBareKingMatingMaterial(position, true))
                return MopUpBonus(position, true);
            if (whiteOther == 0UL && HasBareKingMatingMaterial(position, false))
                return -MopUpBonus(position, false);
            return 0;
        }

        private static bool HasBareKingMatingMaterial(Position position, bool white)
        {
            if (position.PieceBitboard(Pieces.Of(white, 0)) != 0UL)
                return false;
            if (position.PieceBitboard(Pieces.Of(white, 4)) != 0UL
                || position.PieceBitboard(Pieces.Of(white, 3)) != 0UL)
            {
                return true;
            }

            ulong bishops = position.PieceBitboard(Pieces.Of(white, 2));
            int bishopCount = Bitboards.PopCount(bishops);
            int knightCount = Bitboards.PopCount(position.PieceBitboard(Pieces.Of(white, 1)));
            if (bishopCount != 0 && knightCount != 0)
                return true;
            if (knightCount >= 3)
                return true;
            if (bishopCount < 2)
                return false;

            const ulong lightSquares = 0x55AA55AA55AA55AAUL;
            return (bishops & lightSquares) != 0UL && (bishops & ~lightSquares) != 0UL;
        }

        private static int MopUpBonus(Position position, bool strongWhite)
        {
            int strongKing = Bitboards.LeastSignificantBit(
                position.PieceBitboard(strongWhite ? Piece.WhiteKing : Piece.BlackKing));
            int weakKing = Bitboards.LeastSignificantBit(
                position.PieceBitboard(strongWhite ? Piece.BlackKing : Piece.WhiteKing));
            int kingDistance = Math.Abs(Board.FileOf(strongKing) - Board.FileOf(weakKing))
                + Math.Abs(Board.RankOf(strongKing) - Board.RankOf(weakKing));
            int proximity = 14 - kingDistance;

            ulong bishops = position.PieceBitboard(Pieces.Of(strongWhite, 2));
            ulong knights = position.PieceBitboard(Pieces.Of(strongWhite, 1));
            bool bishopAndKnight = Bitboards.PopCount(bishops) == 1
                && Bitboards.PopCount(knights) == 1
                && position.PieceBitboard(Pieces.Of(strongWhite, 3)) == 0UL
                && position.PieceBitboard(Pieces.Of(strongWhite, 4)) == 0UL;
            if (bishopAndKnight)
            {
                int bishopSquare = Bitboards.LeastSignificantBit(bishops);
                bool lightBishop = ((Board.FileOf(bishopSquare) + Board.RankOf(bishopSquare)) & 1) == 0;
                int firstCorner = lightBishop ? Board.ParseSquare("a1") : Board.ParseSquare("a8");
                int secondCorner = lightBishop ? Board.ParseSquare("h8") : Board.ParseSquare("h1");
                int cornerDistance = Math.Min(
                    ManhattanDistance(weakKing, firstCorner),
                    ManhattanDistance(weakKing, secondCorner));
                return (7 - Math.Min(7, cornerDistance)) * 35 + proximity * 10;
            }

            int edgeDistance = Math.Min(
                Math.Min(Board.FileOf(weakKing), 7 - Board.FileOf(weakKing)),
                Math.Min(Board.RankOf(weakKing), 7 - Board.RankOf(weakKing)));
            return (3 - edgeDistance) * 40 + proximity * 8;
        }

        private static int ManhattanDistance(int first, int second)
        {
            return Math.Abs(Board.FileOf(first) - Board.FileOf(second))
                + Math.Abs(Board.RankOf(first) - Board.RankOf(second));
        }

        private static int ChebyshevDistance(int first, int second)
        {
            return Math.Max(
                Math.Abs(Board.FileOf(first) - Board.FileOf(second)),
                Math.Abs(Board.RankOf(first) - Board.RankOf(second)));
        }

        private static int PassedPawnKingProximity(
            Position position,
            bool white,
            ulong passedPawns)
        {
            if (passedPawns == 0UL)
                return 0;

            ulong ownKingBoard = position.PieceBitboard(
                white ? Piece.WhiteKing : Piece.BlackKing);
            ulong enemyKingBoard = position.PieceBitboard(
                white ? Piece.BlackKing : Piece.WhiteKing);
            if (ownKingBoard == 0UL || enemyKingBoard == 0UL)
                return 0;

            int ownKing = Bitboards.LeastSignificantBit(ownKingBoard);
            int enemyKing = Bitboards.LeastSignificantBit(enemyKingBoard);
            int colorOffset = white ? 0 : 64 * 64;
            int bonus = 0;
            while (passedPawns != 0UL)
            {
                int square = Bitboards.PopLeastSignificantBit(ref passedPawns);
                int tableOffset = colorOffset + square * 64;
                bonus += PassedPawnKingProximityTable[tableOffset + ownKing]
                    - PassedPawnKingProximityTable[tableOffset + enemyKing];
            }
            return bonus;
        }

        private static void EvaluateSide(Position position, bool white, ref int mg, ref int eg, ref int phase)
        {
            int offset = white ? 0 : 6;
            ulong friendly = position.Occupied(white);
            ulong occupied = position.Occupied();
            ulong friendlyPawns = position.PieceBitboard(Pieces.Of(white, 0));
            ulong enemyPawns = position.PieceBitboard(Pieces.Of(!white, 0));

            for (int type = 0; type < 6; ++type)
            {
                ulong pieces = position.PieceBitboard((Piece)(offset + type));
                int count = Bitboards.PopCount(pieces);
                phase += PhaseWeight[type] * count;

                ulong iterator = pieces;
                while (iterator != 0UL)
                {
                    int square = Bitboards.PopLeastSignificantBit(ref iterator);
                    int file = Board.FileOf(square);
                    mg += BaseMiddlegame[offset + type, square];
                    eg += BaseEndgame[offset + type, square];

                    switch (type)
                    {
                        case 0:
                            break;
                        case 1:
                            mg += Bitboards.PopCount(Bitboards.KnightAttacks[square] & ~friendly) * 4;
                            eg += Bitboards.PopCount(Bitboards.KnightAttacks[square] & ~friendly) * 3;
                            break;
                        case 2:
                            int bishopMobility = Bitboards.PopCount(Bitboards.BishopAttacks(square, occupied) & ~friendly);
                            mg += bishopMobility * 4;
                            eg += bishopMobility * 5;
                            break;
                        case 3:
                            int rookMobility = Bitboards.PopCount(Bitboards.RookAttacks(square, occupied) & ~friendly);
                            mg += rookMobility * 2;
                            eg += rookMobility * 3;
                            ulong fileMask = FileMasks[file];
                            bool friendlyPawnOnFile = (friendlyPawns & fileMask) != 0UL;
                            bool enemyPawnOnFile = (enemyPawns & fileMask) != 0UL;
                            if (!friendlyPawnOnFile)
                            {
                                mg += enemyPawnOnFile ? 16 : 20;
                                eg += enemyPawnOnFile ? 13 : 12;
                            }
                            break;
                        case 4:
                            int queenMobility = Bitboards.PopCount(Bitboards.QueenAttacks(square, occupied) & ~friendly);
                            mg += queenMobility;
                            eg += queenMobility * 2;
                            break;
                        case 5:
                            EvaluateKingShield(position, white, square, ref mg);
                            EvaluateKingPressure(position, white, square, occupied, ref mg);
                            break;
                    }
                }
            }

            if (Bitboards.PopCount(position.PieceBitboard((Piece)(offset + 2))) >= 2)
            {
                mg += 28;
                eg += 38;
            }
        }

        private static PawnTerms ComputePawnTerms(ulong whitePawns, ulong blackPawns)
        {
            PawnTerms terms = new PawnTerms();
            EvaluatePawnStructure(
                true,
                whitePawns,
                blackPawns,
                ref terms.WhiteMg,
                ref terms.WhiteEg,
                ref terms.WhitePassedPawns);
            EvaluatePawnStructure(
                false,
                blackPawns,
                whitePawns,
                ref terms.BlackMg,
                ref terms.BlackEg,
                ref terms.BlackPassedPawns);
            return terms;
        }

        private static void EvaluatePawnStructure(
            bool white,
            ulong friendlyPawns,
            ulong enemyPawns,
            ref int mg,
            ref int eg,
            ref ulong passedPawns)
        {
            ulong iterator = friendlyPawns;
            while (iterator != 0UL)
            {
                int square = Bitboards.PopLeastSignificantBit(ref iterator);
                int file = Board.FileOf(square);
                int rank = Board.RankOf(square);
                int relativeRank = white ? rank : 7 - rank;

                ulong adjacentFiles = AdjacentFileMasks[file];
                bool isolated = (friendlyPawns & adjacentFiles) == 0UL;
                if (isolated)
                {
                    mg -= 5;
                    eg -= 1;
                }

                int color = white ? 0 : 1;
                if ((enemyPawns & PassedPawnMasks[color, square]) == 0UL)
                {
                    passedPawns |= Board.Bit(square);
                    int advance = relativeRank * relativeRank;
                    mg += advance * 2 - 5;
                    eg += advance * 5 - 5;
                }

                if ((friendlyPawns & adjacentFiles & PawnSupportMasks[square]) != 0UL)
                {
                    mg += 3;
                    eg += 5;
                }
            }

            for (int file = 0; file < 8; ++file)
            {
                int pawnsOnFile = Bitboards.PopCount(friendlyPawns & FileMasks[file]);
                if (pawnsOnFile > 1)
                {
                    mg -= (pawnsOnFile - 1) * 7;
                    eg -= (pawnsOnFile - 1) * 13;
                }
            }
        }

        private static void EvaluateKingShield(Position position, bool white, int kingSquare, ref int mg)
        {
            int kingFile = Board.FileOf(kingSquare);
            int kingRank = Board.RankOf(kingSquare);
            int forward = white ? 1 : -1;
            Piece pawn = white ? Piece.WhitePawn : Piece.BlackPawn;
            for (int df = -1; df <= 1; ++df)
            {
                int file = kingFile + df;
                int rank = kingRank + forward;
                if (!Board.OnBoard(file, rank))
                    continue;
                if (position.PieceAt(rank * 8 + file) == pawn)
                    mg += 11;
                else
                    mg -= 8;
            }
        }

        private static void EvaluateKingPressure(
            Position position,
            bool white,
            int kingSquare,
            ulong occupied,
            ref int mg)
        {
            ulong zone = Bitboards.KingAttacks[kingSquare] | Board.Bit(kingSquare);
            int enemyOffset = white ? 6 : 0;
            int enemyColor = white ? 1 : 0;
            int pressure = 0;
            int attackers = 0;

            ulong pawns = position.PieceBitboard((Piece)enemyOffset);
            while (pawns != 0UL)
            {
                int square = Bitboards.PopLeastSignificantBit(ref pawns);
                int hits = Bitboards.PopCount(Bitboards.PawnAttacks[enemyColor, square] & zone);
                if (hits != 0)
                    pressure += hits;
            }

            for (int type = 1; type <= 4; ++type)
            {
                ulong pieces = position.PieceBitboard((Piece)(enemyOffset + type));
                int weight = type == 4 ? 5 : (type == 3 ? 3 : 2);
                while (pieces != 0UL)
                {
                    int square = Bitboards.PopLeastSignificantBit(ref pieces);
                    ulong attacks = type == 1
                        ? Bitboards.KnightAttacks[square]
                        : (type == 2
                            ? Bitboards.BishopAttacks(square, occupied)
                            : (type == 3
                                ? Bitboards.RookAttacks(square, occupied)
                                : Bitboards.QueenAttacks(square, occupied)));
                    int hits = Bitboards.PopCount(attacks & zone);
                    if (hits == 0)
                        continue;
                    ++attackers;
                    pressure += hits * weight;
                }
            }

            mg -= pressure * 2 + attackers * attackers;
        }

        private static int[,] BuildBaseScores(bool middlegame)
        {
            int[,] scores = new int[12, 64];
            for (int piece = 0; piece < 12; ++piece)
            {
                bool white = piece < 6;
                int type = piece % 6;
                for (int square = 0; square < 64; ++square)
                {
                    int file = Board.FileOf(square);
                    int absoluteRank = Board.RankOf(square);
                    int relativeRank = white ? absoluteRank : 7 - absoluteRank;
                    int centerDistance = Math.Abs(file * 2 - 7) + Math.Abs(absoluteRank * 2 - 7);
                    int score = middlegame ? MiddlegameMaterial[type] : EndgameMaterial[type];
                    switch (type)
                    {
                        case 0:
                            score += middlegame
                                ? relativeRank * 7 + (7 - Math.Abs(file * 2 - 7))
                                : relativeRank * 12 + (7 - Math.Abs(file * 2 - 7)) / 2;
                            break;
                        case 1:
                            score += middlegame
                                ? 34 - centerDistance * 4 + relativeRank * 2
                                : 22 - centerDistance * 3;
                            break;
                        case 2:
                            score += middlegame ? 24 - centerDistance * 2 : 18 - centerDistance;
                            break;
                        case 3:
                            score += middlegame ? relativeRank * 2 : 7 - Math.Abs(file * 2 - 7);
                            if (relativeRank == 6)
                                score += middlegame ? 18 : 28;
                            break;
                        case 4:
                            if (middlegame && relativeRank > 1)
                                score -= (relativeRank - 1) * 4;
                            break;
                        case 5:
                            if (middlegame)
                            {
                                int castleFileDistance = Math.Min(Math.Abs(file - 1), Math.Abs(file - 6));
                                score += 28 - relativeRank * 16 - castleFileDistance * 7;
                            }
                            else
                            {
                                score += 38 - centerDistance * 5;
                            }
                            break;
                    }
                    scores[piece, square] = score;
                }
            }
            return scores;
        }

        private static ulong[] BuildFileMasks()
        {
            ulong[] masks = new ulong[8];
            for (int file = 0; file < 8; ++file)
                masks[file] = Bitboards.FileA << file;
            return masks;
        }

        private static ulong[] BuildAdjacentFileMasks()
        {
            ulong[] masks = new ulong[8];
            for (int file = 0; file < 8; ++file)
            {
                if (file > 0) masks[file] |= Bitboards.FileA << (file - 1);
                if (file < 7) masks[file] |= Bitboards.FileA << (file + 1);
            }
            return masks;
        }

        private static ulong[,] BuildPassedPawnMasks()
        {
            ulong[,] masks = new ulong[2, 64];
            for (int square = 0; square < 64; ++square)
            {
                int file = Board.FileOf(square);
                int rank = Board.RankOf(square);
                for (int targetFile = Math.Max(0, file - 1); targetFile <= Math.Min(7, file + 1); ++targetFile)
                {
                    for (int targetRank = rank + 1; targetRank < 8; ++targetRank)
                        masks[0, square] |= Board.Bit(targetRank * 8 + targetFile);
                    for (int targetRank = rank - 1; targetRank >= 0; --targetRank)
                        masks[1, square] |= Board.Bit(targetRank * 8 + targetFile);
                }
            }
            return masks;
        }

        private static byte[] BuildPassedPawnKingProximityTable()
        {
            byte[] table = new byte[2 * 64 * 64];
            for (int color = 0; color < 2; ++color)
            {
                bool white = color == 0;
                int colorOffset = color * 64 * 64;
                for (int pawnSquare = 0; pawnSquare < 64; ++pawnSquare)
                {
                    int file = Board.FileOf(pawnSquare);
                    int rank = Board.RankOf(pawnSquare);
                    int frontRank = rank + (white ? 1 : -1);
                    if (!Board.OnBoard(file, frontRank))
                        continue;

                    int relativeRank = white ? rank : 7 - rank;
                    int rankWeight = relativeRank - 1;
                    rankWeight *= rankWeight;
                    int frontSquare = frontRank * 8 + file;
                    int tableOffset = colorOffset + pawnSquare * 64;
                    for (int kingSquare = 0; kingSquare < 64; ++kingSquare)
                    {
                        int proximity = Math.Max(
                            0, 5 - ChebyshevDistance(kingSquare, frontSquare));
                        table[tableOffset + kingSquare] =
                            (byte)(rankWeight * proximity);
                    }
                }
            }
            return table;
        }

        private static ulong[] BuildPawnSupportMasks()
        {
            ulong[] masks = new ulong[64];
            for (int square = 0; square < 64; ++square)
            {
                int rank = Board.RankOf(square);
                if (rank > 0) masks[square] |= 0xFFUL << ((rank - 1) * 8);
                masks[square] |= 0xFFUL << (rank * 8);
                if (rank < 7) masks[square] |= 0xFFUL << ((rank + 1) * 8);
            }
            return masks;
        }
    }
}
