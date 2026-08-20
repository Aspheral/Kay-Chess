using System;

namespace KayChess.Core.ProductionNnue
{
    /// <summary>
    /// Sparse piece and king feature contract for Kay's production NNUE work.
    /// The implementation is generated from arithmetic so there is no imported
    /// feature table or network data.
    /// </summary>
    internal static class HalfKAv2Hm
    {
        internal const int PieceSquareChannels = 11;
        internal const int PieceSquaresPerBucket = PieceSquareChannels * 64;
        internal const int KingBucketCount = 32;
        internal const int FeatureCount = KingBucketCount * PieceSquaresPerBucket;
        internal const int MaximumActiveFeatures = 32;

        internal static int FeatureIndex(
            bool perspectiveWhite,
            int kingSquare,
            Piece piece,
            int pieceSquare)
        {
            if ((uint)kingSquare >= 64U)
                throw new ArgumentOutOfRangeException("kingSquare");
            if ((uint)pieceSquare >= 64U)
                throw new ArgumentOutOfRangeException("pieceSquare");
            if (piece == Piece.None)
                throw new ArgumentException("Production NNUE features require an occupied square", "piece");

            int verticalMask = perspectiveWhite ? 0 : 56;
            int horizontalMask = Board.FileOf(kingSquare) < 4 ? 7 : 0;
            int orientedKing = kingSquare ^ verticalMask;
            int orientedPiece = pieceSquare ^ verticalMask ^ horizontalMask;
            int mirroredKingFile = Math.Max(
                Board.FileOf(orientedKing),
                7 - Board.FileOf(orientedKing));
            int bucket = (7 - Board.RankOf(orientedKing)) * 4
                + (7 - mirroredKingFile);

            int pieceType = Pieces.TypeOf(piece);
            int channel = pieceType == 5
                ? 10
                : pieceType * 2
                    + (Pieces.IsWhite(piece) == perspectiveWhite ? 0 : 1);
            int index = bucket * PieceSquaresPerBucket + channel * 64 + orientedPiece;
            if ((uint)index >= FeatureCount)
                throw new InvalidOperationException("Production NNUE feature index is outside its contract");
            return index;
        }

        internal static int KingBucket(bool perspectiveWhite, int kingSquare)
        {
            if ((uint)kingSquare >= 64U)
                throw new ArgumentOutOfRangeException("kingSquare");
            int orientedKing = kingSquare ^ (perspectiveWhite ? 0 : 56);
            int mirroredKingFile = Math.Max(
                Board.FileOf(orientedKing),
                7 - Board.FileOf(orientedKing));
            return (7 - Board.RankOf(orientedKing)) * 4
                + (7 - mirroredKingFile);
        }

        internal static int EnumerateActiveFeatures(
            Position position,
            bool perspectiveWhite,
            int[] destination)
        {
            if (position == null)
                throw new ArgumentNullException("position");
            if (destination == null || destination.Length < MaximumActiveFeatures)
            {
                throw new ArgumentException(
                    "The production NNUE feature buffer must hold 32 entries",
                    "destination");
            }

            int occupiedCount = Bitboards.PopCount(position.Occupied());
            if (occupiedCount > MaximumActiveFeatures)
            {
                throw new InvalidOperationException(
                    "Production NNUE supports standard positions with at most 32 pieces");
            }

            Piece perspectiveKing = perspectiveWhite
                ? Piece.WhiteKing : Piece.BlackKing;
            ulong kingBoard = position.PieceBitboard(perspectiveKing);
            if (kingBoard == 0UL)
                throw new InvalidOperationException("Production NNUE requires both kings");
            int kingSquare = Bitboards.LeastSignificantBit(kingBoard);

            int count = 0;
            for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
            {
                Piece piece = (Piece)pieceIndex;
                ulong pieces = position.PieceBitboard(piece);
                while (pieces != 0UL)
                {
                    int square = Bitboards.PopLeastSignificantBit(ref pieces);
                    destination[count++] = FeatureIndex(
                        perspectiveWhite, kingSquare, piece, square);
                }
            }
            return count;
        }
    }
}
