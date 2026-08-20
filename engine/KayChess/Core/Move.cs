using System;

namespace KayChess.Core
{
    public enum Piece : byte
    {
        WhitePawn = 0,
        WhiteKnight = 1,
        WhiteBishop = 2,
        WhiteRook = 3,
        WhiteQueen = 4,
        WhiteKing = 5,
        BlackPawn = 6,
        BlackKnight = 7,
        BlackBishop = 8,
        BlackRook = 9,
        BlackQueen = 10,
        BlackKing = 11,
        None = 12
    }

    [Flags]
    public enum MoveFlags : byte
    {
        Quiet = 0,
        Capture = 1,
        DoublePush = 2,
        EnPassant = 4,
        Castle = 8,
        Promotion = 16
    }

    [Flags]
    public enum CastlingRights : byte
    {
        None = 0,
        WhiteKingSide = 1,
        WhiteQueenSide = 2,
        BlackKingSide = 4,
        BlackQueenSide = 8
    }

    /// <summary>
    /// A compact immutable chess move. The packed representation keeps TT entries small
    /// and makes move comparisons a single integer operation.
    /// </summary>
    public struct Move : IEquatable<Move>
    {
        private readonly uint _data;

        public static readonly Move None = default(Move);

        public Move(int from, int to, MoveFlags flags, int promotionType)
        {
            _data = (uint)(from | (to << 6) | (promotionType << 12) | ((int)flags << 15));
        }

        public Move(int from, int to, MoveFlags flags)
            : this(from, to, flags, 0)
        {
        }

        private Move(uint packedData)
        {
            _data = packedData;
        }

        public int From { get { return (int)(_data & 63U); } }
        public int To { get { return (int)((_data >> 6) & 63U); } }
        public int PromotionType { get { return (int)((_data >> 12) & 7U); } }
        public MoveFlags Flags { get { return (MoveFlags)((_data >> 15) & 31U); } }
        public uint Data { get { return _data; } }
        public bool IsNone { get { return _data == 0U; } }
        public bool IsCapture { get { return (Flags & (MoveFlags.Capture | MoveFlags.EnPassant)) != 0; } }
        public bool IsPromotion { get { return (Flags & MoveFlags.Promotion) != 0; } }
        public bool IsQuiet { get { return !IsCapture && !IsPromotion; } }

        public static Move FromData(uint packedData) { return new Move(packedData); }

        public string ToUci()
        {
            if (IsNone)
                return "0000";

            char[] text = IsPromotion ? new char[5] : new char[4];
            text[0] = (char)('a' + Board.FileOf(From));
            text[1] = (char)('1' + Board.RankOf(From));
            text[2] = (char)('a' + Board.FileOf(To));
            text[3] = (char)('1' + Board.RankOf(To));
            if (IsPromotion)
            {
                text[4] = PromotionType == 1 ? 'n'
                    : PromotionType == 2 ? 'b'
                    : PromotionType == 3 ? 'r'
                    : 'q';
            }
            return new string(text);
        }

        public bool Equals(Move other) { return _data == other._data; }
        public override bool Equals(object obj) { return obj is Move && Equals((Move)obj); }
        public override int GetHashCode() { return unchecked((int)_data); }
        public override string ToString() { return ToUci(); }
        public static bool operator ==(Move left, Move right) { return left._data == right._data; }
        public static bool operator !=(Move left, Move right) { return left._data != right._data; }
    }

    public static class Pieces
    {
        private const string FenCharacters = "PNBRQKpnbrqk";

        public static bool IsWhite(Piece piece) { return piece <= Piece.WhiteKing; }
        public static int TypeOf(Piece piece) { return (int)piece % 6; }
        public static Piece Of(bool white, int type) { return (Piece)((white ? 0 : 6) + type); }

        public static char ToFen(Piece piece)
        {
            return piece < Piece.None ? FenCharacters[(int)piece] : ' ';
        }

        public static Piece FromFen(char value)
        {
            int index = FenCharacters.IndexOf(value);
            return index < 0 ? Piece.None : (Piece)index;
        }

        public static Piece PromotionPiece(bool white, int promotionType)
        {
            int type = promotionType >= 1 && promotionType <= 4 ? promotionType : 4;
            return Of(white, type);
        }
    }

    public static class Board
    {
        public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";

        public static ulong Bit(int square) { return 1UL << square; }
        public static int FileOf(int square) { return square & 7; }
        public static int RankOf(int square) { return square >> 3; }
        public static bool OnBoard(int file, int rank) { return (uint)file < 8U && (uint)rank < 8U; }

        public static int ParseSquare(string value)
        {
            if (value == null || value.Length != 2 || value[0] < 'a' || value[0] > 'h' || value[1] < '1' || value[1] > '8')
                return -1;
            return (value[1] - '1') * 8 + value[0] - 'a';
        }

        public static string SquareName(int square)
        {
            if ((uint)square >= 64U)
                return "-";
            return new string(new[] { (char)('a' + FileOf(square)), (char)('1' + RankOf(square)) });
        }
    }
}
