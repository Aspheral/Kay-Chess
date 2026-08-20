using System;
using KayChess.Core;

namespace KayChess.Search
{
    /// <summary>
    /// Static exchange evaluation (SEE) for a move's destination square. It follows
    /// alternating least-valuable attackers while updating occupancy so discovered
    /// bishop, rook, and queen attacks enter the exchange at the correct time.
    /// </summary>
    public static class StaticExchange
    {
        private const int MaximumExchangeDepth = 31;

        public static int Evaluate(Position position, Move move)
        {
            return Evaluate(position, move, new int[MaximumExchangeDepth + 1]);
        }

        internal static int Evaluate(Position position, Move move, int[] gains)
        {
            if (position == null) throw new ArgumentNullException("position");
            if (gains == null || gains.Length <= MaximumExchangeDepth)
                throw new ArgumentException("SEE gain buffer must contain at least 32 entries", "gains");
            if (!move.IsCapture && !move.IsPromotion)
                return 0;

            bool movingWhite = position.WhiteToMove;
            Piece movingPiece = position.PieceAt(move.From);
            if (movingPiece == Piece.None)
                return 0;

            int capturedSquare = (move.Flags & MoveFlags.EnPassant) != 0
                ? move.To + (movingWhite ? -8 : 8)
                : move.To;
            Piece capturedPiece = position.PieceAt(capturedSquare);
            int promotionBonus = move.IsPromotion
                ? Value(Pieces.PromotionPiece(movingWhite, move.PromotionType)) - Value(movingPiece)
                : 0;

            gains[0] = Value(capturedPiece) + promotionBonus;
            int occupantValue = move.IsPromotion
                ? Value(Pieces.PromotionPiece(movingWhite, move.PromotionType))
                : Value(movingPiece);

            ulong occupied = position.Occupied();
            occupied &= ~Board.Bit(move.From);
            if (capturedPiece != Piece.None)
                occupied &= ~Board.Bit(capturedSquare);
            occupied |= Board.Bit(move.To);

            bool attackingWhite = !movingWhite;
            int depth = 0;
            while (depth < MaximumExchangeDepth)
            {
                Piece attacker;
                int attackerSquare;
                ulong attackers = AttackersTo(position, move.To, occupied);
                if (!TryLeastValuableAttacker(position, attackers, occupied, attackingWhite, out attacker, out attackerSquare))
                    break;

                ulong nextOccupied = occupied & ~Board.Bit(attackerSquare);
                if (Pieces.TypeOf(attacker) == 5)
                {
                    ulong opposingAttackers = AttackersTo(position, move.To, nextOccupied)
                        & position.Occupied(!attackingWhite) & nextOccupied;
                    if (opposingAttackers != 0UL)
                        break;
                }

                ++depth;
                int recapturePromotionBonus = Pieces.TypeOf(attacker) == 0
                    && Board.RankOf(move.To) == (attackingWhite ? 7 : 0)
                    ? Value(Pieces.Of(attackingWhite, 4)) - Value(attacker)
                    : 0;
                gains[depth] = occupantValue + recapturePromotionBonus - gains[depth - 1];
                occupantValue = recapturePromotionBonus != 0
                    ? Value(Pieces.Of(attackingWhite, 4))
                    : Value(attacker);
                occupied = nextOccupied;
                attackingWhite = !attackingWhite;
            }

            while (depth > 0)
            {
                gains[depth - 1] = -Math.Max(-gains[depth - 1], gains[depth]);
                --depth;
            }
            return gains[0];
        }

        internal static int Value(Piece piece)
        {
            if (piece == Piece.None)
                return 0;
            switch (Pieces.TypeOf(piece))
            {
                case 0: return 100;
                case 1: return 320;
                case 2: return 335;
                case 3: return 500;
                case 4: return 950;
                default: return 20000;
            }
        }

        private static ulong AttackersTo(Position position, int target, ulong occupied)
        {
            ulong whitePawns = Bitboards.PawnAttacks[1, target] & position.PieceBitboard(Piece.WhitePawn);
            ulong blackPawns = Bitboards.PawnAttacks[0, target] & position.PieceBitboard(Piece.BlackPawn);
            ulong knights = Bitboards.KnightAttacks[target]
                & (position.PieceBitboard(Piece.WhiteKnight) | position.PieceBitboard(Piece.BlackKnight));
            ulong bishopsAndQueens = Bitboards.BishopAttacks(target, occupied)
                & (position.PieceBitboard(Piece.WhiteBishop) | position.PieceBitboard(Piece.BlackBishop)
                    | position.PieceBitboard(Piece.WhiteQueen) | position.PieceBitboard(Piece.BlackQueen));
            ulong rooksAndQueens = Bitboards.RookAttacks(target, occupied)
                & (position.PieceBitboard(Piece.WhiteRook) | position.PieceBitboard(Piece.BlackRook)
                    | position.PieceBitboard(Piece.WhiteQueen) | position.PieceBitboard(Piece.BlackQueen));
            ulong kings = Bitboards.KingAttacks[target]
                & (position.PieceBitboard(Piece.WhiteKing) | position.PieceBitboard(Piece.BlackKing));
            return (whitePawns | blackPawns | knights | bishopsAndQueens | rooksAndQueens | kings) & occupied;
        }

        private static bool TryLeastValuableAttacker(
            Position position,
            ulong attackers,
            ulong occupied,
            bool white,
            out Piece attacker,
            out int square)
        {
            int offset = white ? 0 : 6;
            for (int type = 0; type < 6; ++type)
            {
                ulong candidates = attackers & occupied & position.PieceBitboard((Piece)(offset + type));
                while (candidates != 0UL)
                {
                    int candidateSquare = Bitboards.PopLeastSignificantBit(ref candidates);
                    ulong nextOccupied = occupied & ~Board.Bit(candidateSquare);
                    if (type != 5 && WouldExposeKing(position, white, nextOccupied))
                        continue;
                    attacker = (Piece)(offset + type);
                    square = candidateSquare;
                    return true;
                }
            }
            attacker = Piece.None;
            square = -1;
            return false;
        }

        private static bool WouldExposeKing(Position position, bool white, ulong occupied)
        {
            Piece kingPiece = white ? Piece.WhiteKing : Piece.BlackKing;
            ulong king = position.PieceBitboard(kingPiece) & occupied;
            if (king == 0UL)
                return false;
            int kingSquare = Bitboards.LeastSignificantBit(king);
            int enemyOffset = white ? 6 : 0;
            ulong diagonalAttackers = position.PieceBitboard((Piece)(enemyOffset + 2))
                | position.PieceBitboard((Piece)(enemyOffset + 4));
            if ((Bitboards.BishopAttacks(kingSquare, occupied) & diagonalAttackers & occupied) != 0UL)
                return true;
            ulong orthogonalAttackers = position.PieceBitboard((Piece)(enemyOffset + 3))
                | position.PieceBitboard((Piece)(enemyOffset + 4));
            return (Bitboards.RookAttacks(kingSquare, occupied) & orthogonalAttackers & occupied) != 0UL;
        }
    }
}
