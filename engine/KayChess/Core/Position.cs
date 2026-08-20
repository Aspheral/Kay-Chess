using System;
using System.Collections.Generic;
using System.Text;

namespace KayChess.Core
{
    public struct UndoState
    {
        internal Move Move;
        internal Piece MovingPiece;
        internal Piece CapturedPiece;
        internal int CapturedSquare;
        internal CastlingRights Castling;
        internal int EnPassantSquare;
        internal int HalfmoveClock;
        internal int FullmoveNumber;
        internal ulong Key;
    }

    public struct NullUndoState
    {
        internal bool WhiteToMove;
        internal int EnPassantSquare;
        internal int HalfmoveClock;
        internal ulong Key;
    }

    /// <summary>
    /// Mutable bitboard position with incremental Zobrist hashing and reversible moves.
    /// Square zero is a1 and square 63 is h8.
    /// </summary>
    public sealed class Position
    {
        public const int MaximumMoves = 256;

        private static readonly int[] RayFileDeltas = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] RayRankDeltas = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private readonly ulong[] _pieces;
        private readonly Piece[] _board;
        private ulong _whiteOccupied;
        private ulong _blackOccupied;
        private ulong _allOccupied;

        public bool WhiteToMove { get; private set; }
        public CastlingRights Castling { get; private set; }
        public int EnPassantSquare { get; private set; }
        public int HalfmoveClock { get; private set; }
        public int FullmoveNumber { get; private set; }
        public ulong Key { get; private set; }

        /// <summary>
        /// Search hash that separates positions by their rule 50 state. The
        /// repetition key deliberately remains independent of the clock.
        /// </summary>
        internal ulong TranspositionKey
        {
            get
            {
                int clock = HalfmoveClock < 100 ? HalfmoveClock : 100;
                return Key ^ Zobrist.HalfmoveClock[clock];
            }
        }

        public Position()
            : this(true)
        {
        }

        private Position(bool initialize)
        {
            _pieces = new ulong[12];
            _board = new Piece[64];
            EnPassantSquare = -1;
            FullmoveNumber = 1;
            if (initialize)
                LoadFen(Board.StartFen);
        }

        private Position(Position other)
        {
            _pieces = (ulong[])other._pieces.Clone();
            _board = (Piece[])other._board.Clone();
            _whiteOccupied = other._whiteOccupied;
            _blackOccupied = other._blackOccupied;
            _allOccupied = other._allOccupied;
            WhiteToMove = other.WhiteToMove;
            Castling = other.Castling;
            EnPassantSquare = other.EnPassantSquare;
            HalfmoveClock = other.HalfmoveClock;
            FullmoveNumber = other.FullmoveNumber;
            Key = other.Key;
        }

        public static Position FromFen(string fen)
        {
            Position position = new Position(false);
            position.LoadFen(fen);
            return position;
        }

        public Position Clone() { return new Position(this); }

        public ulong PieceBitboard(Piece piece)
        {
            return piece < Piece.None ? _pieces[(int)piece] : 0UL;
        }

        public ulong Occupied()
        {
            return _allOccupied;
        }

        public ulong Occupied(bool white)
        {
            return white ? _whiteOccupied : _blackOccupied;
        }

        public Piece PieceAt(int square)
        {
            if ((uint)square >= 64U)
                return Piece.None;
            return _board[square];
        }

        public bool IsSquareAttacked(int square, bool byWhite)
        {
            return AttackersToSquare(square, byWhite, _allOccupied, 0UL) != 0UL;
        }

        public bool IsInCheck(bool white)
        {
            ulong king = _pieces[white ? (int)Piece.WhiteKing : (int)Piece.BlackKing];
            return king == 0UL || IsSquareAttacked(Bitboards.LeastSignificantBit(king), !white);
        }

        public int GenerateLegalMoves(Move[] moves)
        {
            return GenerateLegalMoves(moves, false);
        }

        /// <summary>
        /// Generates legal moves into a caller-owned buffer. Tactical-only generation
        /// includes captures, en passant, and every promotion (including quiet promotions).
        /// </summary>
        public int GenerateLegalMoves(Move[] moves, bool tacticalOnly)
        {
            if (moves == null || moves.Length < MaximumMoves)
                throw new ArgumentException("Move buffer must contain at least 256 entries", "moves");

            int pseudoCount = GeneratePseudoLegalMoves(moves, tacticalOnly);
            int legalCount = 0;
            bool movingWhite = WhiteToMove;
            ulong kingBoard = _pieces[movingWhite ? (int)Piece.WhiteKing : (int)Piece.BlackKing];
            if (kingBoard == 0UL)
                return 0;
            int kingSquare = Bitboards.LeastSignificantBit(kingBoard);
            ulong checkers = AttackersToSquare(kingSquare, !movingWhite, _allOccupied, 0UL);
            int checkerCount = Bitboards.PopCount(checkers);
            ulong pinned = FindPinnedPieces(movingWhite, kingSquare);
            ulong evasionMask = ulong.MaxValue;
            if (checkerCount == 1)
            {
                int checkerSquare = Bitboards.LeastSignificantBit(checkers);
                evasionMask = Board.Bit(checkerSquare) | SquaresBetween(kingSquare, checkerSquare);
            }

            for (int i = 0; i < pseudoCount; ++i)
            {
                Move move = moves[i];
                Piece movingPiece = _board[move.From];

                // En passant changes occupancy on two files and has rare discovered-check
                // edge cases, so verify its at-most-two candidates directly.
                if ((move.Flags & MoveFlags.EnPassant) != 0)
                {
                    UndoState epUndo = MakeMove(move);
                    bool legalEnPassant = !IsInCheck(movingWhite);
                    UnmakeMove(epUndo);
                    if (legalEnPassant)
                        moves[legalCount++] = move;
                    continue;
                }

                if (Pieces.TypeOf(movingPiece) == 5)
                {
                    if ((move.Flags & MoveFlags.Castle) != 0 || KingMoveIsSafe(move, movingWhite))
                        moves[legalCount++] = move;
                    continue;
                }

                if (checkerCount >= 2)
                    continue;
                if ((pinned & Board.Bit(move.From)) != 0UL && !SquaresAreCollinear(kingSquare, move.From, move.To))
                    continue;
                if (checkerCount == 1 && (evasionMask & Board.Bit(move.To)) == 0UL)
                    continue;
                moves[legalCount++] = move;
            }
            return legalCount;
        }

        internal int GenerateLegalMovesReference(Move[] moves, bool tacticalOnly)
        {
            if (moves == null || moves.Length < MaximumMoves)
                throw new ArgumentException("Move buffer must contain at least 256 entries", "moves");
            int pseudoCount = GeneratePseudoLegalMoves(moves, tacticalOnly);
            int legalCount = 0;
            bool movingWhite = WhiteToMove;
            for (int i = 0; i < pseudoCount; ++i)
            {
                Move move = moves[i];
                UndoState undo = MakeMove(move);
                bool legal = !IsInCheck(movingWhite);
                UnmakeMove(undo);
                if (legal)
                    moves[legalCount++] = move;
            }
            return legalCount;
        }

        public bool TryParseUciMove(string text, out Move move)
        {
            move = Move.None;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            string normalized = text.Trim().ToLowerInvariant();
            Move[] moves = new Move[MaximumMoves];
            int count = GenerateLegalMoves(moves);
            for (int i = 0; i < count; ++i)
            {
                if (string.Equals(moves[i].ToUci(), normalized, StringComparison.Ordinal))
                {
                    move = moves[i];
                    return true;
                }
            }
            return false;
        }

        public UndoState MakeMove(Move move)
        {
            Piece movingPiece = PieceAt(move.From);
            if (movingPiece == Piece.None)
                throw new InvalidOperationException("Cannot move from an empty square");

            bool white = Pieces.IsWhite(movingPiece);
            int capturedSquare = (move.Flags & MoveFlags.EnPassant) != 0
                ? move.To + (white ? -8 : 8)
                : move.To;
            Piece capturedPiece = PieceAt(capturedSquare);

            UndoState undo = new UndoState
            {
                Move = move,
                MovingPiece = movingPiece,
                CapturedPiece = capturedPiece,
                CapturedSquare = capturedSquare,
                Castling = Castling,
                EnPassantSquare = EnPassantSquare,
                HalfmoveClock = HalfmoveClock,
                FullmoveNumber = FullmoveNumber,
                Key = Key
            };

            RemoveStateHash();
            RemovePiece(movingPiece, move.From);
            if (capturedPiece != Piece.None)
                RemovePiece(capturedPiece, capturedSquare);

            Piece destinationPiece = (move.Flags & MoveFlags.Promotion) != 0
                ? Pieces.PromotionPiece(white, move.PromotionType)
                : movingPiece;
            AddPiece(destinationPiece, move.To);

            if ((move.Flags & MoveFlags.Castle) != 0)
                MoveCastlingRook(move.To, true);

            UpdateCastlingRights(movingPiece, move.From, move.To);
            EnPassantSquare = (move.Flags & MoveFlags.DoublePush) != 0 ? (move.From + move.To) / 2 : -1;
            HalfmoveClock = Pieces.TypeOf(movingPiece) == 0 || capturedPiece != Piece.None ? 0 : HalfmoveClock + 1;
            if (!WhiteToMove)
                ++FullmoveNumber;
            WhiteToMove = !WhiteToMove;
            Key ^= Zobrist.SideToMove;
            AddStateHash();
            return undo;
        }

        public void UnmakeMove(UndoState undo)
        {
            Move move = undo.Move;
            bool white = Pieces.IsWhite(undo.MovingPiece);
            Piece destinationPiece = (move.Flags & MoveFlags.Promotion) != 0
                ? Pieces.PromotionPiece(white, move.PromotionType)
                : undo.MovingPiece;

            RemovePiece(destinationPiece, move.To);
            AddPiece(undo.MovingPiece, move.From);
            if (undo.CapturedPiece != Piece.None)
                AddPiece(undo.CapturedPiece, undo.CapturedSquare);
            if ((move.Flags & MoveFlags.Castle) != 0)
                MoveCastlingRook(move.To, false);

            WhiteToMove = white;
            Castling = undo.Castling;
            EnPassantSquare = undo.EnPassantSquare;
            HalfmoveClock = undo.HalfmoveClock;
            FullmoveNumber = undo.FullmoveNumber;
            Key = undo.Key;
        }

        public NullUndoState MakeNullMove()
        {
            NullUndoState undo = new NullUndoState
            {
                WhiteToMove = WhiteToMove,
                EnPassantSquare = EnPassantSquare,
                HalfmoveClock = HalfmoveClock,
                Key = Key
            };
            RemoveStateHash();
            EnPassantSquare = -1;
            ++HalfmoveClock;
            WhiteToMove = !WhiteToMove;
            Key ^= Zobrist.SideToMove;
            AddStateHash();
            return undo;
        }

        public void UnmakeNullMove(NullUndoState undo)
        {
            WhiteToMove = undo.WhiteToMove;
            EnPassantSquare = undo.EnPassantSquare;
            HalfmoveClock = undo.HalfmoveClock;
            Key = undo.Key;
        }

        public bool HasNonPawnMaterial(bool white)
        {
            int offset = white ? 0 : 6;
            return (_pieces[offset + 1] | _pieces[offset + 2] | _pieces[offset + 3] | _pieces[offset + 4]) != 0UL;
        }

        public bool IsInsufficientMaterial()
        {
            if ((_pieces[(int)Piece.WhitePawn] | _pieces[(int)Piece.BlackPawn]
                | _pieces[(int)Piece.WhiteRook] | _pieces[(int)Piece.BlackRook]
                | _pieces[(int)Piece.WhiteQueen] | _pieces[(int)Piece.BlackQueen]) != 0UL)
                return false;

            int knights = Bitboards.PopCount(_pieces[(int)Piece.WhiteKnight] | _pieces[(int)Piece.BlackKnight]);
            ulong bishops = _pieces[(int)Piece.WhiteBishop] | _pieces[(int)Piece.BlackBishop];
            int bishopCount = Bitboards.PopCount(bishops);
            if (knights + bishopCount <= 1)
                return true;
            if (knights != 0)
                return false;

            const ulong lightSquares = 0x55AA55AA55AA55AAUL;
            return (bishops & lightSquares) == 0UL || (bishops & ~lightSquares) == 0UL;
        }

        public ulong Perft(int depth)
        {
            if (depth < 0)
                throw new ArgumentOutOfRangeException("depth");
            Move[][] buffers = new Move[Math.Max(1, depth)][];
            for (int i = 0; i < buffers.Length; ++i)
                buffers[i] = new Move[MaximumMoves];
            return PerftInternal(depth, 0, buffers);
        }

        public IDictionary<string, ulong> PerftDivide(int depth)
        {
            if (depth < 1)
                throw new ArgumentOutOfRangeException("depth");
            SortedDictionary<string, ulong> result = new SortedDictionary<string, ulong>(StringComparer.Ordinal);
            Move[] root = new Move[MaximumMoves];
            int count = GenerateLegalMoves(root);
            for (int i = 0; i < count; ++i)
            {
                UndoState undo = MakeMove(root[i]);
                ulong nodes = Perft(depth - 1);
                UnmakeMove(undo);
                result[root[i].ToUci()] = nodes;
            }
            return result;
        }

        public string ToFen()
        {
            StringBuilder builder = new StringBuilder(96);
            for (int rank = 7; rank >= 0; --rank)
            {
                int empty = 0;
                for (int file = 0; file < 8; ++file)
                {
                    Piece piece = PieceAt(rank * 8 + file);
                    if (piece == Piece.None)
                    {
                        ++empty;
                    }
                    else
                    {
                        if (empty != 0)
                        {
                            builder.Append(empty);
                            empty = 0;
                        }
                        builder.Append(Pieces.ToFen(piece));
                    }
                }
                if (empty != 0)
                    builder.Append(empty);
                if (rank != 0)
                    builder.Append('/');
            }

            builder.Append(WhiteToMove ? " w " : " b ");
            if (Castling == CastlingRights.None)
            {
                builder.Append('-');
            }
            else
            {
                if ((Castling & CastlingRights.WhiteKingSide) != 0) builder.Append('K');
                if ((Castling & CastlingRights.WhiteQueenSide) != 0) builder.Append('Q');
                if ((Castling & CastlingRights.BlackKingSide) != 0) builder.Append('k');
                if ((Castling & CastlingRights.BlackQueenSide) != 0) builder.Append('q');
            }
            builder.Append(' ');
            builder.Append(EnPassantSquare >= 0 ? Board.SquareName(EnPassantSquare) : "-");
            builder.Append(' ').Append(HalfmoveClock).Append(' ').Append(FullmoveNumber);
            return builder.ToString();
        }

        public ulong RecomputeKeyForValidation()
        {
            return ComputeKey();
        }

        private ulong AttackersToSquare(int square, bool byWhite, ulong occupied, ulong removedPieces)
        {
            int offset = byWhite ? 0 : 6;
            ulong available = occupied & ~removedPieces;
            ulong pawns = _pieces[offset] & available;
            ulong knights = _pieces[offset + 1] & available;
            ulong bishops = _pieces[offset + 2] & available;
            ulong rooks = _pieces[offset + 3] & available;
            ulong queens = _pieces[offset + 4] & available;
            ulong king = _pieces[offset + 5] & available;
            int reversePawnColor = byWhite ? 1 : 0;
            return (Bitboards.PawnAttacks[reversePawnColor, square] & pawns)
                | (Bitboards.KnightAttacks[square] & knights)
                | (Bitboards.BishopAttacks(square, occupied) & (bishops | queens))
                | (Bitboards.RookAttacks(square, occupied) & (rooks | queens))
                | (Bitboards.KingAttacks[square] & king);
        }

        private bool KingMoveIsSafe(Move move, bool movingWhite)
        {
            ulong removedEnemy = move.IsCapture ? Board.Bit(move.To) : 0UL;
            ulong occupiedAfterMove = _allOccupied & ~Board.Bit(move.From);
            return AttackersToSquare(move.To, !movingWhite, occupiedAfterMove, removedEnemy) == 0UL;
        }

        private ulong FindPinnedPieces(bool white, int kingSquare)
        {
            ulong pinned = 0UL;
            int kingFile = Board.FileOf(kingSquare);
            int kingRank = Board.RankOf(kingSquare);
            for (int direction = 0; direction < RayFileDeltas.Length; ++direction)
            {
                int candidate = -1;
                int file = kingFile + RayFileDeltas[direction];
                int rank = kingRank + RayRankDeltas[direction];
                while (Board.OnBoard(file, rank))
                {
                    int square = rank * 8 + file;
                    Piece piece = _board[square];
                    if (piece != Piece.None)
                    {
                        if (Pieces.IsWhite(piece) == white)
                        {
                            if (candidate >= 0 || Pieces.TypeOf(piece) == 5)
                                break;
                            candidate = square;
                        }
                        else
                        {
                            if (candidate >= 0)
                            {
                                int type = Pieces.TypeOf(piece);
                                bool matchingSlider = direction < 4
                                    ? type == 3 || type == 4
                                    : type == 2 || type == 4;
                                if (matchingSlider)
                                    pinned |= Board.Bit(candidate);
                            }
                            break;
                        }
                    }
                    file += RayFileDeltas[direction];
                    rank += RayRankDeltas[direction];
                }
            }
            return pinned;
        }

        private static ulong SquaresBetween(int from, int to)
        {
            int fromFile = Board.FileOf(from);
            int fromRank = Board.RankOf(from);
            int fileDifference = Board.FileOf(to) - fromFile;
            int rankDifference = Board.RankOf(to) - fromRank;
            if (fileDifference != 0 && rankDifference != 0
                && Math.Abs(fileDifference) != Math.Abs(rankDifference))
                return 0UL;
            if (fileDifference == 0 && rankDifference == 0)
                return 0UL;

            int fileStep = Math.Sign(fileDifference);
            int rankStep = Math.Sign(rankDifference);
            ulong between = 0UL;
            int file = fromFile + fileStep;
            int rank = fromRank + rankStep;
            while (file != Board.FileOf(to) || rank != Board.RankOf(to))
            {
                between |= Board.Bit(rank * 8 + file);
                file += fileStep;
                rank += rankStep;
            }
            return between;
        }

        private static bool SquaresAreCollinear(int first, int second, int third)
        {
            int firstToSecondFile = Board.FileOf(second) - Board.FileOf(first);
            int firstToSecondRank = Board.RankOf(second) - Board.RankOf(first);
            int firstToThirdFile = Board.FileOf(third) - Board.FileOf(first);
            int firstToThirdRank = Board.RankOf(third) - Board.RankOf(first);
            return firstToSecondFile * firstToThirdRank == firstToSecondRank * firstToThirdFile;
        }

        private ulong PerftInternal(int depth, int ply, Move[][] buffers)
        {
            if (depth == 0)
                return 1UL;
            Move[] moves = buffers[ply];
            int count = GenerateLegalMoves(moves);
            if (depth == 1)
                return (ulong)count;

            ulong nodes = 0UL;
            for (int i = 0; i < count; ++i)
            {
                UndoState undo = MakeMove(moves[i]);
                nodes += PerftInternal(depth - 1, ply + 1, buffers);
                UnmakeMove(undo);
            }
            return nodes;
        }

        private int GeneratePseudoLegalMoves(Move[] moves, bool tacticalOnly)
        {
            int count = 0;
            bool white = WhiteToMove;
            int offset = white ? 0 : 6;
            ulong occupied = Occupied();
            ulong friendly = Occupied(white);
            ulong enemy = Occupied(!white);
            ulong enemyKing = _pieces[offset + (white ? 11 : -1)];
            enemy &= ~enemyKing;

            ulong pawns = _pieces[offset];
            int direction = white ? 8 : -8;
            int startRank = white ? 1 : 6;
            int promotionRank = white ? 7 : 0;
            while (pawns != 0UL)
            {
                int from = Bitboards.PopLeastSignificantBit(ref pawns);
                int to = from + direction;
                if ((uint)to < 64U && (occupied & Board.Bit(to)) == 0UL)
                {
                    if (Board.RankOf(to) == promotionRank)
                    {
                        AddPromotions(moves, ref count, from, to, MoveFlags.Promotion);
                    }
                    else if (!tacticalOnly)
                    {
                        AddMove(moves, ref count, new Move(from, to, MoveFlags.Quiet));
                        int jump = from + direction * 2;
                        if (Board.RankOf(from) == startRank && (occupied & Board.Bit(jump)) == 0UL)
                            AddMove(moves, ref count, new Move(from, jump, MoveFlags.DoublePush));
                    }
                }

                ulong captures = Bitboards.PawnAttacks[white ? 0 : 1, from];
                ulong targets = captures & enemy;
                while (targets != 0UL)
                {
                    int target = Bitboards.PopLeastSignificantBit(ref targets);
                    MoveFlags flags = MoveFlags.Capture;
                    if (Board.RankOf(target) == promotionRank)
                        AddPromotions(moves, ref count, from, target, flags | MoveFlags.Promotion);
                    else
                        AddMove(moves, ref count, new Move(from, target, flags));
                }
                if (EnPassantSquare >= 0 && (captures & Board.Bit(EnPassantSquare)) != 0UL)
                {
                    int capturedSquare = EnPassantSquare + (white ? -8 : 8);
                    Piece expectedPawn = white ? Piece.BlackPawn : Piece.WhitePawn;
                    if (PieceAt(capturedSquare) == expectedPawn)
                        AddMove(moves, ref count, new Move(from, EnPassantSquare, MoveFlags.Capture | MoveFlags.EnPassant));
                }
            }

            ulong knights = _pieces[offset + 1];
            while (knights != 0UL)
            {
                int from = Bitboards.PopLeastSignificantBit(ref knights);
                ulong targets = Bitboards.KnightAttacks[from] & ~friendly & ~enemyKing;
                AddPieceMoves(moves, ref count, from, targets, enemy, tacticalOnly);
            }

            ulong bishops = _pieces[offset + 2];
            while (bishops != 0UL)
            {
                int from = Bitboards.PopLeastSignificantBit(ref bishops);
                ulong targets = Bitboards.BishopAttacks(from, occupied) & ~friendly & ~enemyKing;
                AddPieceMoves(moves, ref count, from, targets, enemy, tacticalOnly);
            }

            ulong rooks = _pieces[offset + 3];
            while (rooks != 0UL)
            {
                int from = Bitboards.PopLeastSignificantBit(ref rooks);
                ulong targets = Bitboards.RookAttacks(from, occupied) & ~friendly & ~enemyKing;
                AddPieceMoves(moves, ref count, from, targets, enemy, tacticalOnly);
            }

            ulong queens = _pieces[offset + 4];
            while (queens != 0UL)
            {
                int from = Bitboards.PopLeastSignificantBit(ref queens);
                ulong targets = Bitboards.QueenAttacks(from, occupied) & ~friendly & ~enemyKing;
                AddPieceMoves(moves, ref count, from, targets, enemy, tacticalOnly);
            }

            ulong kings = _pieces[offset + 5];
            if (kings != 0UL)
            {
                int from = Bitboards.LeastSignificantBit(kings);
                ulong targets = Bitboards.KingAttacks[from] & ~friendly & ~enemyKing;
                AddPieceMoves(moves, ref count, from, targets, enemy, tacticalOnly);
                if (!tacticalOnly)
                    AddCastlingMoves(moves, ref count, white, from);
            }
            return count;
        }

        private void AddCastlingMoves(Move[] moves, ref int count, bool white, int kingSquare)
        {
            if (IsInCheck(white))
                return;
            ulong occupiedWithoutKing = _allOccupied & ~Board.Bit(kingSquare);

            if (white && kingSquare == 4)
            {
                if ((Castling & CastlingRights.WhiteKingSide) != 0
                    && PieceAt(7) == Piece.WhiteRook && PieceAt(5) == Piece.None && PieceAt(6) == Piece.None
                    && AttackersToSquare(5, false, occupiedWithoutKing, 0UL) == 0UL
                    && AttackersToSquare(6, false, occupiedWithoutKing, 0UL) == 0UL)
                    AddMove(moves, ref count, new Move(4, 6, MoveFlags.Castle));
                if ((Castling & CastlingRights.WhiteQueenSide) != 0
                    && PieceAt(0) == Piece.WhiteRook && PieceAt(1) == Piece.None
                    && PieceAt(2) == Piece.None && PieceAt(3) == Piece.None
                    && AttackersToSquare(3, false, occupiedWithoutKing, 0UL) == 0UL
                    && AttackersToSquare(2, false, occupiedWithoutKing, 0UL) == 0UL)
                    AddMove(moves, ref count, new Move(4, 2, MoveFlags.Castle));
            }
            else if (!white && kingSquare == 60)
            {
                if ((Castling & CastlingRights.BlackKingSide) != 0
                    && PieceAt(63) == Piece.BlackRook && PieceAt(61) == Piece.None && PieceAt(62) == Piece.None
                    && AttackersToSquare(61, true, occupiedWithoutKing, 0UL) == 0UL
                    && AttackersToSquare(62, true, occupiedWithoutKing, 0UL) == 0UL)
                    AddMove(moves, ref count, new Move(60, 62, MoveFlags.Castle));
                if ((Castling & CastlingRights.BlackQueenSide) != 0
                    && PieceAt(56) == Piece.BlackRook && PieceAt(57) == Piece.None
                    && PieceAt(58) == Piece.None && PieceAt(59) == Piece.None
                    && AttackersToSquare(59, true, occupiedWithoutKing, 0UL) == 0UL
                    && AttackersToSquare(58, true, occupiedWithoutKing, 0UL) == 0UL)
                    AddMove(moves, ref count, new Move(60, 58, MoveFlags.Castle));
            }
        }

        private static void AddPieceMoves(Move[] moves, ref int count, int from, ulong targets, ulong enemy, bool tacticalOnly)
        {
            if (tacticalOnly)
                targets &= enemy;
            while (targets != 0UL)
            {
                int to = Bitboards.PopLeastSignificantBit(ref targets);
                MoveFlags flags = (enemy & Board.Bit(to)) != 0UL ? MoveFlags.Capture : MoveFlags.Quiet;
                AddMove(moves, ref count, new Move(from, to, flags));
            }
        }

        private static void AddPromotions(Move[] moves, ref int count, int from, int to, MoveFlags flags)
        {
            AddMove(moves, ref count, new Move(from, to, flags, 4));
            AddMove(moves, ref count, new Move(from, to, flags, 3));
            AddMove(moves, ref count, new Move(from, to, flags, 2));
            AddMove(moves, ref count, new Move(from, to, flags, 1));
        }

        private static void AddMove(Move[] moves, ref int count, Move move)
        {
            if (count >= moves.Length)
                throw new InvalidOperationException("Legal move buffer overflow");
            moves[count++] = move;
        }

        private void LoadFen(string fen)
        {
            if (string.IsNullOrWhiteSpace(fen))
                throw new ArgumentException("FEN cannot be empty", "fen");

            string[] fields = fen.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 6)
                throw new ArgumentException("FEN must contain exactly six fields", "fen");

            for (int i = 0; i < _pieces.Length; ++i)
                _pieces[i] = 0UL;
            for (int square = 0; square < _board.Length; ++square)
                _board[square] = Piece.None;
            _whiteOccupied = 0UL;
            _blackOccupied = 0UL;
            _allOccupied = 0UL;

            string[] ranks = fields[0].Split('/');
            if (ranks.Length != 8)
                throw new ArgumentException("FEN board must contain eight ranks", "fen");
            for (int fenRank = 0; fenRank < 8; ++fenRank)
            {
                int file = 0;
                string rankText = ranks[fenRank];
                for (int i = 0; i < rankText.Length; ++i)
                {
                    char value = rankText[i];
                    if (value >= '1' && value <= '8')
                    {
                        file += value - '0';
                    }
                    else
                    {
                        Piece piece = Pieces.FromFen(value);
                        if (piece == Piece.None || file >= 8)
                            throw new ArgumentException("FEN contains an invalid piece placement", "fen");
                        int square = (7 - fenRank) * 8 + file;
                        _pieces[(int)piece] |= Board.Bit(square);
                        _board[square] = piece;
                        ++file;
                    }
                }
                if (file != 8)
                    throw new ArgumentException("Every FEN rank must contain eight squares", "fen");
            }

            if (Bitboards.PopCount(_pieces[(int)Piece.WhiteKing]) != 1
                || Bitboards.PopCount(_pieces[(int)Piece.BlackKing]) != 1)
                throw new ArgumentException("FEN must contain exactly one king per side", "fen");
            if (((_pieces[(int)Piece.WhitePawn] | _pieces[(int)Piece.BlackPawn]) & (Bitboards.Rank1 | Bitboards.Rank8)) != 0UL)
                throw new ArgumentException("FEN cannot place a pawn on the first or eighth rank", "fen");

            for (int piece = 0; piece < 6; ++piece)
                _whiteOccupied |= _pieces[piece];
            for (int piece = 6; piece < 12; ++piece)
                _blackOccupied |= _pieces[piece];
            _allOccupied = _whiteOccupied | _blackOccupied;

            if (fields[1] == "w") WhiteToMove = true;
            else if (fields[1] == "b") WhiteToMove = false;
            else throw new ArgumentException("FEN side-to-move must be w or b", "fen");

            Castling = CastlingRights.None;
            if (fields[2] != "-")
            {
                for (int i = 0; i < fields[2].Length; ++i)
                {
                    char right = fields[2][i];
                    CastlingRights flag = right == 'K' ? CastlingRights.WhiteKingSide
                        : right == 'Q' ? CastlingRights.WhiteQueenSide
                        : right == 'k' ? CastlingRights.BlackKingSide
                        : right == 'q' ? CastlingRights.BlackQueenSide
                        : CastlingRights.None;
                    if (flag == CastlingRights.None || (Castling & flag) != 0)
                        throw new ArgumentException("FEN contains invalid castling rights", "fen");
                    Castling |= flag;
                }
            }

            EnPassantSquare = fields[3] == "-" ? -1 : Board.ParseSquare(fields[3]);
            if (fields[3] != "-" && EnPassantSquare < 0)
                throw new ArgumentException("FEN contains an invalid en-passant square", "fen");
            if (EnPassantSquare >= 0)
            {
                int expectedRank = WhiteToMove ? 5 : 2;
                if (Board.RankOf(EnPassantSquare) != expectedRank)
                    throw new ArgumentException("FEN en-passant square is inconsistent with side to move", "fen");
            }

            int halfmove;
            int fullmove;
            if (!int.TryParse(fields[4], out halfmove) || halfmove < 0)
                throw new ArgumentException("FEN contains an invalid halfmove clock", "fen");
            if (!int.TryParse(fields[5], out fullmove) || fullmove < 1)
                throw new ArgumentException("FEN contains an invalid fullmove number", "fen");
            HalfmoveClock = halfmove;
            FullmoveNumber = fullmove;
            Key = ComputeKey();
        }

        private void UpdateCastlingRights(Piece movingPiece, int from, int to)
        {
            if (movingPiece == Piece.WhiteKing)
                Castling &= ~(CastlingRights.WhiteKingSide | CastlingRights.WhiteQueenSide);
            else if (movingPiece == Piece.BlackKing)
                Castling &= ~(CastlingRights.BlackKingSide | CastlingRights.BlackQueenSide);

            if (from == 0 || to == 0) Castling &= ~CastlingRights.WhiteQueenSide;
            if (from == 7 || to == 7) Castling &= ~CastlingRights.WhiteKingSide;
            if (from == 56 || to == 56) Castling &= ~CastlingRights.BlackQueenSide;
            if (from == 63 || to == 63) Castling &= ~CastlingRights.BlackKingSide;
        }

        private void MoveCastlingRook(int kingDestination, bool forward)
        {
            int rookFrom;
            int rookTo;
            Piece rook;
            if (kingDestination == 6) { rookFrom = 7; rookTo = 5; rook = Piece.WhiteRook; }
            else if (kingDestination == 2) { rookFrom = 0; rookTo = 3; rook = Piece.WhiteRook; }
            else if (kingDestination == 62) { rookFrom = 63; rookTo = 61; rook = Piece.BlackRook; }
            else if (kingDestination == 58) { rookFrom = 56; rookTo = 59; rook = Piece.BlackRook; }
            else throw new InvalidOperationException("Invalid castling destination");

            if (!forward)
            {
                int swap = rookFrom;
                rookFrom = rookTo;
                rookTo = swap;
            }
            RemovePiece(rook, rookFrom);
            AddPiece(rook, rookTo);
        }

        private void AddPiece(Piece piece, int square)
        {
            ulong squareBit = Board.Bit(square);
            _pieces[(int)piece] |= squareBit;
            _board[square] = piece;
            if (Pieces.IsWhite(piece))
                _whiteOccupied |= squareBit;
            else
                _blackOccupied |= squareBit;
            _allOccupied |= squareBit;
            Key ^= Zobrist.PieceSquare[(int)piece, square];
        }

        private void RemovePiece(Piece piece, int square)
        {
            ulong squareBit = Board.Bit(square);
            _pieces[(int)piece] &= ~squareBit;
            _board[square] = Piece.None;
            if (Pieces.IsWhite(piece))
                _whiteOccupied &= ~squareBit;
            else
                _blackOccupied &= ~squareBit;
            _allOccupied &= ~squareBit;
            Key ^= Zobrist.PieceSquare[(int)piece, square];
        }

        private void RemoveStateHash()
        {
            Key ^= Zobrist.Castling[(int)Castling];
            if (HasHashableEnPassant())
                Key ^= Zobrist.EnPassantFile[Board.FileOf(EnPassantSquare)];
        }

        private void AddStateHash()
        {
            Key ^= Zobrist.Castling[(int)Castling];
            if (HasHashableEnPassant())
                Key ^= Zobrist.EnPassantFile[Board.FileOf(EnPassantSquare)];
        }

        private bool HasHashableEnPassant()
        {
            if (EnPassantSquare < 0)
                return false;
            int capturedSquare = EnPassantSquare + (WhiteToMove ? -8 : 8);
            Piece expectedPawn = WhiteToMove ? Piece.BlackPawn : Piece.WhitePawn;
            if (PieceAt(capturedSquare) != expectedPawn)
                return false;
            ulong pawns = _pieces[WhiteToMove ? (int)Piece.WhitePawn : (int)Piece.BlackPawn];
            int reversePawnColor = WhiteToMove ? 1 : 0;
            ulong candidates = Bitboards.PawnAttacks[reversePawnColor, EnPassantSquare] & pawns;
            if (candidates == 0UL)
                return false;

            ulong kingBoard = _pieces[WhiteToMove ? (int)Piece.WhiteKing : (int)Piece.BlackKing];
            if (kingBoard == 0UL)
                return false;
            int kingSquare = Bitboards.LeastSignificantBit(kingBoard);
            ulong capturedBit = Board.Bit(capturedSquare);
            ulong targetBit = Board.Bit(EnPassantSquare);
            while (candidates != 0UL)
            {
                int from = Bitboards.PopLeastSignificantBit(ref candidates);
                ulong occupiedAfterCapture = (_allOccupied & ~Board.Bit(from) & ~capturedBit) | targetBit;
                if (AttackersToSquare(
                    kingSquare, !WhiteToMove, occupiedAfterCapture, capturedBit) == 0UL)
                    return true;
            }
            return false;
        }

        private ulong ComputeKey()
        {
            ulong key = 0UL;
            for (int piece = 0; piece < 12; ++piece)
            {
                ulong board = _pieces[piece];
                while (board != 0UL)
                {
                    int square = Bitboards.PopLeastSignificantBit(ref board);
                    key ^= Zobrist.PieceSquare[piece, square];
                }
            }
            if (!WhiteToMove)
                key ^= Zobrist.SideToMove;
            key ^= Zobrist.Castling[(int)Castling];
            if (HasHashableEnPassant())
                key ^= Zobrist.EnPassantFile[Board.FileOf(EnPassantSquare)];
            return key;
        }
    }
}
