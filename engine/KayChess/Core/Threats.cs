namespace KayChess.Core
{
    /// <summary>
    /// Pseudo-legal attack maps used by threat-aware move ordering and future
    /// evaluator inputs. A pinned piece still contributes attacks, matching the
    /// conventional ordering heuristic: the map describes immediate geometric
    /// danger rather than proving that a capture is legal.
    /// </summary>
    internal static class Threats
    {
        internal struct LesserPieceThreats
        {
            private readonly ulong _minor;
            private readonly ulong _rook;
            private readonly ulong _queen;
            private readonly ulong _king;

            internal LesserPieceThreats(ulong minor, ulong rook, ulong queen, ulong king)
            {
                _minor = minor;
                _rook = rook;
                _queen = queen;
                _king = king;
            }

            internal ulong ForPieceType(int pieceType)
            {
                switch (pieceType)
                {
                    case 1:
                    case 2:
                        return _minor;
                    case 3:
                        return _rook;
                    case 4:
                        return _queen;
                    case 5:
                        return _king;
                    default:
                        return 0UL;
                }
            }
        }

        internal static LesserPieceThreats BuildLesserPieceThreats(
            Position position, bool victimWhite)
        {
            bool attackerWhite = !victimWhite;
            ulong pawnAttacks = AttacksByType(position, attackerWhite, 0);
            ulong minorAttacks = pawnAttacks;
            ulong rookAttacks = minorAttacks
                | AttacksByType(position, attackerWhite, 1)
                | AttacksByType(position, attackerWhite, 2);
            ulong queenAttacks = rookAttacks | AttacksByType(position, attackerWhite, 3);
            ulong kingAttacks = queenAttacks | AttacksByType(position, attackerWhite, 4);
            return new LesserPieceThreats(
                minorAttacks, rookAttacks, queenAttacks, kingAttacks);
        }

        internal static ulong AttacksByType(Position position, bool white, int pieceType)
        {
            if (position == null)
                throw new System.ArgumentNullException("position");
            if ((uint)pieceType >= 6U)
                throw new System.ArgumentOutOfRangeException("pieceType");

            ulong occupied = position.Occupied();
            ulong pieces = position.PieceBitboard(Pieces.Of(white, pieceType));
            ulong attacks = 0UL;
            int pawnColor = white ? 0 : 1;
            while (pieces != 0UL)
            {
                int square = Bitboards.PopLeastSignificantBit(ref pieces);
                switch (pieceType)
                {
                    case 0:
                        attacks |= Bitboards.PawnAttacks[pawnColor, square];
                        break;
                    case 1:
                        attacks |= Bitboards.KnightAttacks[square];
                        break;
                    case 2:
                        attacks |= Bitboards.BishopAttacks(square, occupied);
                        break;
                    case 3:
                        attacks |= Bitboards.RookAttacks(square, occupied);
                        break;
                    case 4:
                        attacks |= Bitboards.QueenAttacks(square, occupied);
                        break;
                    default:
                        attacks |= Bitboards.KingAttacks[square];
                        break;
                }
            }
            return attacks;
        }
    }
}
