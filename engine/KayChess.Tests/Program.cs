using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using KayChess.Core;
using KayChess.Core.ProductionNnue;
using KayChess.Hardware;
using KayChess.Search;
using KayChess.Uci;

namespace KayChess.Tests
{
    public static class Program
    {
        private static int _passed;

        public static int Main(string[] args)
        {
            if (args != null && args.Length == 1
                && args[0] == "--production-nnue-stress")
            {
                return RunProductionNnueStressCommand(100000);
            }

            Action[] tests =
            {
                FenRoundTrips,
                RejectsMalformedFen,
                SlidingAttackTablesMatchReference,
                LegalGeneratorMatchesReference,
                CanonicalPerft,
                MoveAndHashRoundTrips,
                Rule50TranspositionKeysAreClockAware,
                Rule50TranspositionKeyRoundTrips,
                HandlesEnPassantPins,
                GeneratesAllPromotions,
                DetectsTerminalPositions,
                EvaluationIsColorSymmetric,
                PassedPawnKingProximityUsesAuditedFormula,
                PassedPawnKingProximityPreservesSymmetryAndExactKpk,
                MopUpEvaluationGuidesMatingMaterial,
                KpkBitbaseClassifiesAndMirrors,
                KpkSearchPreservesOutcome,
                MajorPieceBitbasesClassifyAndMirror,
                MajorPieceSearchPreservesOutcome,
                EvaluationCacheMatchesDirectEvaluation,
                NnueRoundTripsAndOrients,
                NnueV2DenseLayersRoundTrip,
                NnueV3ZeroRelationsPreserveV2,
                NnueV3RelationsRoundTripAndOrient,
                NnueV3IncrementalEvaluationMatchesRefresh,
                NnueIncrementalAccumulatorsMatchRefresh,
                ProductionHalfKaIndexesAreExact,
                ProductionHalfKaSymmetryAndEnumeration,
                ProductionNnueLazyDeltasMatchRefresh,
                ProductionNnueSpecialMovesMatchRefresh,
                ProductionNnueNullMovePreservesAccumulators,
                ProductionNnueExecutionModesMatchScalar,
                ProductionNnueRandomLegalStatesMatchRefresh,
                KaypSyntheticFileAndHeadMatchFrozenContract,
                KaypLoaderRejectsMalformedFiles,
                KaypHeadExecutionModesAndAllocations,
                KaypIncrementalStateMatchesRefresh,
                StaticExchangeScoresTactics,
                LesserPieceThreatMapsTrackDanger,
                FindsForcedMate,
                Rule50MateOutranksDraw,
                MaximumPlyPreservesMateAndStalemate,
                Rule50TranspositionTableIsIsolated,
                WinsHangingQueen,
                AvoidsPoisonedCapture,
                SharedHashSearchersRunConcurrently,
                SharedHashSearchersIsolateRule50State,
                PreCancelledSearchStopsPromptly,
                FixedMoveTimeRetainsSearchBudget,
                HardwareTopologyParsesCpuSets,
                HardwareProfilePolicyIsDeterministic,
                AutoTuneSelectsDeterministicHardwareProfile,
                PassedPawnKingProximityOptionPropagates,
                TranspositionTableHashBudgetIsAccurate,
                SearchRegressionSignatures
            };

            Stopwatch total = Stopwatch.StartNew();
            try
            {
                for (int i = 0; i < tests.Length; ++i)
                {
                    Stopwatch timer = Stopwatch.StartNew();
                    tests[i]();
                    timer.Stop();
                    ++_passed;
                    Console.WriteLine("PASS " + tests[i].Method.Name + " (" + timer.ElapsedMilliseconds + " ms)");
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("FAIL after " + _passed + " tests: " + error);
                return 1;
            }

            total.Stop();
            Console.WriteLine("All " + _passed + " C# engine tests passed in " + total.ElapsedMilliseconds + " ms");
            return 0;
        }

        private static void FenRoundTrips()
        {
            string[] positions =
            {
                Board.StartFen,
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
                "4k3/8/8/3pP3/8/8/8/4K3 w - d6 17 42",
                "8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 b - - 3 27"
            };
            for (int i = 0; i < positions.Length; ++i)
            {
                Position position = Position.FromFen(positions[i]);
                Equal(positions[i], position.ToFen(), "FEN round trip");
                Equal(position.Key, position.RecomputeKeyForValidation(), "FEN key");
            }
        }

        private static void RejectsMalformedFen()
        {
            Throws(delegate { Position.FromFen("8/8/8/8/8/8/8/8 w - - 0 1"); });
            Throws(delegate { Position.FromFen("8/8/8/8/8/8/8/K6k x - - 0 1"); });
            Throws(delegate { Position.FromFen("8/8/8/8/8/8/8/K6k w KK - 0 1"); });
            Throws(delegate { Position.FromFen("8/8/8/8/8/8/8/K5Pk w - - 0 1"); });
        }

        private static void CanonicalPerft()
        {
            Perft(Board.StartFen, 1, 20UL);
            Perft(Board.StartFen, 2, 400UL);
            Perft(Board.StartFen, 3, 8902UL);
            Perft(Board.StartFen, 4, 197281UL);
            Perft(Board.StartFen, 5, 4865609UL);
            Perft("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 3, 97862UL);
            Perft("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1", 4, 43238UL);
            Perft("r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P1PPP/R2Q1RK1 w kq - 0 1", 3, 58574UL);
            Perft("rnbq1k1r/pp1Pbppp/2p2n2/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8", 3, 66352UL);
            Perft("r4rk1/1pp1qppp/p1np1n2/4p3/2B1P3/2N1Q3/PPP2PPP/R3K2R w KQ - 0 10", 3, 79285UL);
        }

        private static void LegalGeneratorMatchesReference()
        {
            Position position = Position.FromFen(Board.StartFen);
            Move[] direct = new Move[Position.MaximumMoves];
            Move[] reference = new Move[Position.MaximumMoves];
            ulong state = 0x4B41595F4C454741UL;
            for (int sample = 0; sample < 500; ++sample)
            {
                int directCount = position.GenerateLegalMoves(direct);
                int referenceCount = position.GenerateLegalMovesReference(reference, false);
                EqualMoveSets(direct, directCount, reference, referenceCount, "legal sample " + sample);

                if ((sample & 3) == 0)
                {
                    int directTacticalCount = position.GenerateLegalMoves(direct, true);
                    int referenceTacticalCount = position.GenerateLegalMovesReference(reference, true);
                    EqualMoveSets(direct, directTacticalCount, reference, referenceTacticalCount,
                        "tactical sample " + sample);
                    directCount = position.GenerateLegalMoves(direct);
                }

                if (directCount == 0 || position.HalfmoveClock >= 120)
                {
                    position = Position.FromFen(Board.StartFen);
                    continue;
                }
                int selected = (int)(NextRandom(ref state) % (ulong)directCount);
                position.MakeMove(direct[selected]);
            }
        }

        private static void SlidingAttackTablesMatchReference()
        {
            ulong state = 0x4B41595F534C4944UL;
            for (int square = 0; square < 64; ++square)
            {
                for (int sample = 0; sample < 256; ++sample)
                {
                    ulong occupied = NextRandom(ref state);
                    ulong expectedBishop = ReferenceSlider(square, occupied, true);
                    ulong expectedRook = ReferenceSlider(square, occupied, false);
                    Equal(expectedBishop, Bitboards.BishopAttacks(square, occupied),
                        "bishop attacks at square " + square);
                    Equal(expectedRook, Bitboards.RookAttacks(square, occupied),
                        "rook attacks at square " + square);
                }
            }
        }

        private static void MoveAndHashRoundTrips()
        {
            Position position = Position.FromFen("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
            VerifyRoundTrip(position, 2);

            Position ep = Position.FromFen("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1");
            VerifyRoundTrip(ep, 2);
        }

        private static void Rule50TranspositionKeysAreClockAware()
        {
            const string board = "7k/8/8/8/8/8/5Q2/6K1 w - - ";
            HashSet<ulong> transpositionKeys = new HashSet<ulong>();
            ulong repetitionKey = Position.FromFen(board + "0 1").Key;
            for (int clock = 0; clock <= 100; ++clock)
            {
                Position position = Position.FromFen(board + clock + " 1");
                Equal(repetitionKey, position.Key,
                    "rule 50 state must not alter the repetition key at clock " + clock);
                True(transpositionKeys.Add(position.TranspositionKey),
                    "rule 50 transposition state collision at clock " + clock);
            }

            Position clock100 = Position.FromFen(board + "100 1");
            Position clock101 = Position.FromFen(board + "101 1");
            Position clock500 = Position.FromFen(board + "500 1");
            Equal(clock100.TranspositionKey, clock101.TranspositionKey,
                "rule 50 transposition key must clamp clock 101");
            Equal(clock100.TranspositionKey, clock500.TranspositionKey,
                "rule 50 transposition key must clamp clocks above 100");
            False(Position.FromFen(board + "0 1").TranspositionKey
                    == Position.FromFen(board + "98 1").TranspositionKey,
                "clock 0 and clock 98 must not share a transposition key");
        }

        private static void Rule50TranspositionKeyRoundTrips()
        {
            Position position = Position.FromFen(
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 37 1");
            ulong originalKey = position.TranspositionKey;
            Equal(originalKey, position.Clone().TranspositionKey,
                "clone transposition key before move");

            Move move;
            True(position.TryParseUciMove("e2a6", out move),
                "round trip move must be legal");
            UndoState undo = position.MakeMove(move);
            Equal(position.TranspositionKey, position.Clone().TranspositionKey,
                "clone transposition key after move");
            position.UnmakeMove(undo);
            Equal(originalKey, position.TranspositionKey,
                "transposition key after move unmake");

            NullUndoState nullUndo = position.MakeNullMove();
            Equal(38, position.HalfmoveClock,
                "null move increments the rule 50 clock");
            Equal(position.TranspositionKey, position.Clone().TranspositionKey,
                "clone transposition key after null move");
            position.UnmakeNullMove(nullUndo);
            Equal(37, position.HalfmoveClock,
                "null move unmake restores the rule 50 clock");
            Equal(originalKey, position.TranspositionKey,
                "transposition key after null move unmake");
        }

        private static void HandlesEnPassantPins()
        {
            Position pinned = Position.FromFen("8/8/8/r4pPK/8/8/8/4k3 w - f6 0 1");
            Position pinnedWithoutTarget = Position.FromFen("8/8/8/r4pPK/8/8/8/4k3 w - - 0 1");
            False(ContainsMove(pinned, "g5f6"), "pinned en-passant capture must be illegal");
            Equal(pinnedWithoutTarget.Key, pinned.Key,
                "illegal en-passant must not affect repetition key");
            Equal(pinnedWithoutTarget.TranspositionKey, pinned.TranspositionKey,
                "illegal en-passant must not affect transposition key");

            Position legal = Position.FromFen("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1");
            Position legalWithoutTarget = Position.FromFen("4k3/8/8/3pP3/8/8/8/4K3 w - - 0 1");
            True(ContainsMove(legal, "e5d6"), "legal en-passant capture missing");
            False(legalWithoutTarget.Key == legal.Key,
                "legal en-passant must affect repetition key");
            False(legalWithoutTarget.TranspositionKey == legal.TranspositionKey,
                "legal en-passant must affect transposition key");

            Position mixed = Position.FromFen("k5r1/8/8/4PpP1/8/8/8/6K1 w - f6 0 1");
            Position mixedWithoutTarget = Position.FromFen("k5r1/8/8/4PpP1/8/8/8/6K1 w - - 0 1");
            False(ContainsMove(mixed, "g5f6"), "pinned en-passant candidate must be illegal");
            True(ContainsMove(mixed, "e5f6"), "second legal en-passant candidate missing");
            False(mixedWithoutTarget.Key == mixed.Key,
                "one legal en-passant candidate must retain the repetition hash");

            Position phantom = Position.FromFen("4k3/8/8/4P3/8/8/8/4K3 w - d6 0 1");
            Position noTarget = Position.FromFen("4k3/8/8/4P3/8/8/8/4K3 w - - 0 1");
            False(ContainsMove(phantom, "e5d6"), "en-passant requires a capturable pawn");
            Equal(noTarget.Key, phantom.Key, "non-capturable en-passant square must not affect repetition key");

            Position incremental = Position.FromFen("8/5p2/8/r5PK/8/8/8/4k3 b - - 0 1");
            ulong originalKey = incremental.Key;
            ulong originalTranspositionKey = incremental.TranspositionKey;
            UndoState undo = incremental.MakeMove(ParseMove(incremental, "f7f5"));
            Position incrementalTwin = Position.FromFen("8/8/8/r4pPK/8/8/8/4k3 w - - 0 2");
            Equal(incrementalTwin.Key, incremental.Key,
                "incremental illegal en-passant repetition key");
            Equal(incrementalTwin.TranspositionKey, incremental.TranspositionKey,
                "incremental illegal en-passant transposition key");
            Equal(incremental.Key, incremental.RecomputeKeyForValidation(),
                "incremental illegal en-passant recomputed key");
            incremental.UnmakeMove(undo);
            Equal(originalKey, incremental.Key,
                "illegal en-passant unmake repetition key");
            Equal(originalTranspositionKey, incremental.TranspositionKey,
                "illegal en-passant unmake transposition key");
        }

        private static void GeneratesAllPromotions()
        {
            Position position = Position.FromFen("4k3/P7/8/8/8/8/8/4K3 w - - 0 1");
            True(ContainsMove(position, "a7a8q"), "queen promotion");
            True(ContainsMove(position, "a7a8r"), "rook promotion");
            True(ContainsMove(position, "a7a8b"), "bishop promotion");
            True(ContainsMove(position, "a7a8n"), "knight promotion");
        }

        private static void DetectsTerminalPositions()
        {
            Position mate = Position.FromFen("7k/6Q1/6K1/8/8/8/8/8 b - - 0 1");
            Move[] moves = new Move[Position.MaximumMoves];
            Equal(0, mate.GenerateLegalMoves(moves), "checkmate move count");
            True(mate.IsInCheck(false), "checkmate check status");

            Position stalemate = Position.FromFen("7k/5K2/6Q1/8/8/8/8/8 b - - 0 1");
            Equal(0, stalemate.GenerateLegalMoves(moves), "stalemate move count");
            False(stalemate.IsInCheck(false), "stalemate check status");
        }

        private static void EvaluationIsColorSymmetric()
        {
            Position white = Position.FromFen(Board.StartFen);
            Position black = Position.FromFen("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR b KQkq - 0 1");
            Equal(Evaluation.Evaluate(white), Evaluation.Evaluate(black), "side-relative start evaluation");

            Position advantage = Position.FromFen("4k3/8/8/8/8/8/4Q3/4K3 w - - 0 1");
            True(Evaluation.Evaluate(advantage) > 800, "queen advantage evaluation");
        }

        private static void PassedPawnKingProximityUsesAuditedFormula()
        {
            Position supported = Position.FromFen(
                "7k/8/8/4P3/4K3/8/P7/8 w - - 0 1");
            int supportedDisabled = Evaluation.Evaluate(supported, null, false);
            int supportedDefault = Evaluation.Evaluate(supported);
            int supportedEnabled = Evaluation.Evaluate(supported, null, true);
            Equal(supportedDisabled + 9, supportedEnabled,
                "enabled supported fourth-rank passer audited bonus");
            Equal(supportedEnabled, supportedDefault,
                "passed-pawn king proximity must default on");
            Searcher searcher = new Searcher(1);
            True(searcher.PassedPawnKingProximity,
                "searcher passed-pawn king proximity must default on");
            Equal(supportedDefault, searcher.EvaluatePosition(supported),
                "default-on passed-pawn evaluation");
            ulong missesBeforeToggle = searcher.EvaluationCacheMisses;

            searcher.SetPassedPawnKingProximity(false);
            False(searcher.PassedPawnKingProximity,
                "passed-pawn king proximity disabled state");
            Equal(supportedDisabled, searcher.EvaluatePosition(supported),
                "explicitly disabled passed-pawn evaluation");
            True(searcher.EvaluationCacheMisses > missesBeforeToggle,
                "option toggle must invalidate cached evaluation");

            searcher.SetPassedPawnKingProximity(true);
            Equal(supportedDefault, searcher.EvaluatePosition(supported),
                "passed-pawn king proximity can be restored");

            Position blockaded = Position.FromFen(
                "8/4k3/8/4P3/8/8/P7/7K w - - 0 1");
            int blockadedDisabled = Evaluation.Evaluate(blockaded, null, false);
            Equal(blockadedDisabled - 36,
                Evaluation.Evaluate(blockaded, null, true),
                "enemy king front-square proximity penalty");

            Evaluation.PawnCache cache = new Evaluation.PawnCache();
            Equal(Evaluation.Evaluate(supported, null, true),
                Evaluation.Evaluate(supported, cache, true),
                "cached supported-passer mask");
            Equal(Evaluation.Evaluate(blockaded, null, true),
                Evaluation.Evaluate(blockaded, cache, true),
                "cached blockaded-passer mask");
            True(cache.Hits > 0UL,
                "king movement should reuse cached passed-pawn bitboards");

            Position phaseFour = Position.FromFen(
                "kr6/8/8/8/4PK2/8/P7/1R6 w - - 0 1");
            int phaseFourDisabled = Evaluation.Evaluate(phaseFour, null, false);
            Equal(phaseFourDisabled + 10,
                Evaluation.Evaluate(phaseFour, null, true),
                "phase-four passer bonus must retain the 20/24 taper");

            Position fullPhase = Position.FromFen(
                "rnbqkbnr/8/8/4P3/8/8/P7/RNBQKBNR w KQkq - 0 1");
            Equal(Evaluation.Evaluate(fullPhase, null, false),
                Evaluation.Evaluate(fullPhase, null, true),
                "full phase must completely taper the passer endgame bonus");
        }

        private static void PassedPawnKingProximityPreservesSymmetryAndExactKpk()
        {
            Position white = Position.FromFen(
                "7k/8/8/4P3/4K3/8/P7/8 w - - 0 1");
            Position blackMirror = Position.FromFen(
                "8/p7/8/4k3/4p3/8/8/7K b - - 0 1");
            Equal(Evaluation.Evaluate(white, null, true),
                Evaluation.Evaluate(blackMirror, null, true),
                "passed-pawn king proximity color symmetry");

            Position exactKpk = Position.FromFen(
                "8/kPK5/8/8/8/8/8/8 w - - 0 1");
            int exactScore;
            True(KpkBitbase.TryEvaluate(exactKpk, out exactScore),
                "passed-pawn option exact KPK probe");
            Equal(exactScore, Evaluation.Evaluate(exactKpk, null, true),
                "passed-pawn option must preserve direct exact KPK score");
            Searcher searcher = new Searcher(1);
            True(searcher.PassedPawnKingProximity,
                "exact KPK search uses the default-on option");
            Equal(exactScore, searcher.EvaluatePosition(exactKpk),
                "passed-pawn option must preserve searched exact KPK score");
        }

        private static void MopUpEvaluationGuidesMatingMaterial()
        {
            Position queenCorner = Position.FromFen("k7/8/8/8/4K3/8/1Q6/8 w - - 0 1");
            Position queenCenter = Position.FromFen("8/8/3k4/8/4K3/8/1Q6/8 w - - 0 1");
            True(Evaluation.Evaluate(queenCorner) > Evaluation.Evaluate(queenCenter),
                "major-piece mop-up should prefer an exposed king");

            Position correctBishopCorner = Position.FromFen("8/8/8/8/4K3/3N4/8/k1B5 w - - 0 1");
            Position wrongBishopCorner = Position.FromFen("8/8/8/8/4K3/3N4/8/2B4k w - - 0 1");
            True(Evaluation.Evaluate(correctBishopCorner) > Evaluation.Evaluate(wrongBishopCorner) + 150,
                "bishop-knight mop-up should prefer the bishop-colored corner");

            Position blackMirror = Position.FromFen("K1b5/8/3n4/4k3/8/8/8/8 b - - 0 1");
            Equal(Evaluation.Evaluate(correctBishopCorner), Evaluation.Evaluate(blackMirror),
                "mop-up color mirroring");
        }

        private static void KpkBitbaseClassifiesAndMirrors()
        {
            Position winningPromotion = Position.FromFen("8/kPK5/8/8/8/8/8/8 w - - 0 1");
            int whiteScore;
            True(KpkBitbase.TryEvaluate(winningPromotion, out whiteScore), "white KPK probe");
            True(whiteScore > 0, "protected promotion should win");

            Position defending = Position.FromFen("8/kPK5/8/8/8/8/8/8 b - - 0 1");
            int defendingScore;
            True(KpkBitbase.TryEvaluate(defending, out defendingScore), "defending KPK probe");
            True(defendingScore < 0, "KPK win should remain side-relative");

            Position mirrored = Position.FromFen("8/8/8/8/8/8/Kpk5/8 b - - 0 1");
            int blackScore;
            True(KpkBitbase.TryEvaluate(mirrored, out blackScore), "mirrored black KPK probe");
            Equal(whiteScore, blackScore, "KPK color mirroring");

            Position rookPawnDraw = Position.FromFen("k7/P7/2K5/8/8/8/8/8 w - - 0 1");
            int drawScore;
            True(KpkBitbase.TryEvaluate(rookPawnDraw, out drawScore), "rook-pawn KPK probe");
            Equal(0, drawScore, "corner rook pawn should draw");

            Position extraPiece = Position.FromFen("k7/P7/2K5/8/8/8/8/7N w - - 0 1");
            False(KpkBitbase.TryEvaluate(extraPiece, out drawScore), "non-KPK material rejection");
        }

        private static void KpkSearchPreservesOutcome()
        {
            Position winning = Position.FromFen("6K1/8/7p/8/8/8/3k4/8 b - - 0 1");
            SearchResult winningResult = Search(winning, 4);
            False(winningResult.BestMove.IsNone, "winning KPK best move");
            UndoState winningUndo = winning.MakeMove(winningResult.BestMove);
            int winningChildScore;
            True(KpkBitbase.TryEvaluate(winning, out winningChildScore), "winning KPK child probe");
            True(winningChildScore < 0, "winning KPK move should preserve the win");
            winning.UnmakeMove(winningUndo);

            Position drawing = Position.FromFen("8/4k3/8/8/8/3pK3/8/8 w - - 0 1");
            SearchResult drawingResult = Search(drawing, 4);
            False(drawingResult.BestMove.IsNone, "drawing KPK best move");
            UndoState drawingUndo = drawing.MakeMove(drawingResult.BestMove);
            int drawingChildScore;
            True(KpkBitbase.TryEvaluate(drawing, out drawingChildScore), "drawing KPK child probe");
            Equal(0, drawingChildScore, "drawing KPK move should preserve the draw");
            drawing.UnmakeMove(drawingUndo);
        }

        private static void MajorPieceBitbasesClassifyAndMirror()
        {
            Position queenWin = Position.FromFen("k7/8/8/8/8/8/4K3/6Q1 w - - 0 1");
            int queenScore;
            True(MajorPieceBitbase.TryEvaluate(queenWin, out queenScore), "KQK probe");
            True(queenScore > 1900, "KQK should be an exact win");

            Position rookWin = Position.FromFen("k7/8/8/8/8/8/4K3/7R w - - 0 1");
            int rookScore;
            True(MajorPieceBitbase.TryEvaluate(rookWin, out rookScore), "KRK probe");
            True(rookScore > 1900, "KRK should be an exact win");

            Position stalemate = Position.FromFen("k7/2Q5/2K5/8/8/8/8/8 b - - 0 1");
            int drawScore;
            True(MajorPieceBitbase.TryEvaluate(stalemate, out drawScore), "KQK stalemate probe");
            Equal(0, drawScore, "KQK stalemate should draw");

            Position capturableQueen = Position.FromFen("8/8/8/8/8/1Qk5/8/K7 b - - 0 1");
            True(MajorPieceBitbase.TryEvaluate(capturableQueen, out drawScore), "capturable KQK probe");
            Equal(0, drawScore, "unprotected capturable queen should draw");

            Position blackMirror = Position.FromFen("K7/8/8/8/8/8/4k3/6q1 b - - 0 1");
            int blackScore;
            True(MajorPieceBitbase.TryEvaluate(blackMirror, out blackScore), "mirrored black KQK probe");
            Equal(queenScore, blackScore, "major-piece bitbase color mirroring");
        }

        private static void MajorPieceSearchPreservesOutcome()
        {
            string[] positions =
            {
                "k7/8/8/8/8/8/4K3/6Q1 w - - 0 1",
                "k7/8/8/8/8/8/4K3/7R w - - 0 1"
            };
            for (int i = 0; i < positions.Length; ++i)
            {
                Position winning = Position.FromFen(positions[i]);
                SearchResult result = Search(winning, 4);
                False(result.BestMove.IsNone, "major-piece bitbase best move");
                UndoState undo = winning.MakeMove(result.BestMove);
                Move[] replies = new Move[Position.MaximumMoves];
                if (winning.GenerateLegalMoves(replies) != 0)
                {
                    int childScore;
                    True(MajorPieceBitbase.TryEvaluate(winning, out childScore),
                        "major-piece child probe");
                    True(childScore < 0, "major-piece search should preserve the exact win");
                }
                winning.UnmakeMove(undo);
            }
        }

        private static void EvaluationCacheMatchesDirectEvaluation()
        {
            Searcher searcher = new Searcher(1);
            Position position = Position.FromFen(Board.StartFen);
            Move[] moves = new Move[Position.MaximumMoves];
            ulong state = 0x4B41595F4556414CUL;

            for (int sample = 0; sample < 200; ++sample)
            {
                int expected = Evaluation.Evaluate(position);
                Equal(expected, searcher.EvaluatePosition(position), "cached evaluation sample " + sample);
                Equal(expected, searcher.EvaluatePosition(position), "reused evaluation sample " + sample);

                int count = position.GenerateLegalMoves(moves);
                if (count == 0 || position.HalfmoveClock >= 120)
                {
                    position = Position.FromFen(Board.StartFen);
                    continue;
                }
                position.MakeMove(moves[(int)(NextRandom(ref state) % (ulong)count)]);
            }

            True(searcher.EvaluationCacheHits >= 200UL, "evaluation cache should reuse exact keys");
            True(searcher.EvaluationCacheMisses > 0UL, "evaluation cache should record misses");
            True(searcher.PawnCacheHits > 0UL, "pawn cache should reuse unchanged pawn structures");
            True(searcher.PawnCacheMisses > 0UL, "pawn cache should record misses");
        }

        private static void NnueRoundTripsAndOrients()
        {
            const int hiddenSize = 1;
            const int quantization = 64;
            short[] featureWeights = new short[NnueNetwork.HalfKpFeatureCount * hiddenSize];
            int whiteQueenFeature = NnueNetwork.FeatureIndex(true, Board.ParseSquare("e1"),
                Piece.WhiteQueen, Board.ParseSquare("d2"));
            featureWeights[whiteQueenFeature] = quantization;
            NnueNetwork network = NnueNetwork.CreateForValidation(
                hiddenSize,
                quantization,
                quantization,
                600,
                new short[hiddenSize],
                featureWeights,
                0,
                new short[] { quantization, -quantization });

            Position white = Position.FromFen("4k3/p7/8/8/8/8/3Q4/4K3 w - - 0 1");
            Position black = Position.FromFen("4k3/p7/8/8/8/8/3Q4/4K3 b - - 0 1");
            int[] whiteAccumulator = new int[hiddenSize];
            int[] blackAccumulator = new int[hiddenSize];
            Equal(600, network.Evaluate(white, whiteAccumulator, blackAccumulator), "NNUE white orientation");
            Equal(-600, network.Evaluate(black, whiteAccumulator, blackAccumulator), "NNUE side-to-move orientation");

            string path = Path.Combine(Path.GetTempPath(), "kay-nnue-" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                network.SaveForValidation(path);
                NnueNetwork loaded = NnueNetwork.Load(path);
                Equal(hiddenSize, loaded.HiddenSize, "NNUE hidden size round trip");
                Equal(600, loaded.Evaluate(white, whiteAccumulator, blackAccumulator), "NNUE file round trip");

                Searcher searcher = new Searcher(1);
                searcher.SetNnue(loaded);
                True(searcher.UsingNnue, "searcher should enable a loaded NNUE");
                Equal(600, searcher.Evaluate(white), "searcher NNUE evaluation");
                searcher.SetNnueBlend(0);
                Equal(Evaluation.Evaluate(white), searcher.Evaluate(white),
                    "zero NNUE blend should preserve handcrafted evaluation");
                searcher.SetNnueBlend(50);
                searcher.SetNnueResidual(true);
                Equal(Evaluation.Evaluate(white) + 300, searcher.Evaluate(white),
                    "residual NNUE should add a scaled correction");
                True(searcher.NnueResidualMode, "searcher should expose residual mode");
                searcher.SetNnueResidual(false);
                searcher.SetNnueBlend(100);
                SearchResult nnueSearch = searcher.Search(
                    white,
                    new List<ulong> { white.Key },
                    new SearchLimits
                    {
                        Depth = 3,
                        Infinite = true,
                        SoftTimeMilliseconds = long.MaxValue,
                        HardTimeMilliseconds = long.MaxValue
                    },
                    null);
                Equal(3, nnueSearch.Depth, "NNUE search depth");
                False(nnueSearch.BestMove.IsNone, "NNUE search should return a move");
                Equal(0UL, searcher.PawnCacheMisses,
                    "100% replacement NNUE search should skip handcrafted evaluation");
                searcher.SetNnue(null);
                False(searcher.UsingNnue, "searcher should restore handcrafted evaluation");

                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    stream.Position = 32;
                    int original = stream.ReadByte();
                    stream.Position = 32;
                    stream.WriteByte((byte)(original ^ 0x5A));
                }
                ThrowsInvalidData(delegate { NnueNetwork.Load(path); });
            }
            finally
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        }

        private static void NnueV2DenseLayersRoundTrip()
        {
            const int hiddenSize = 1;
            const int quantization = 64;
            short[] featureWeights = new short[NnueNetwork.HalfKpFeatureCount];
            int whiteQueenFeature = NnueNetwork.FeatureIndex(true, Board.ParseSquare("e1"),
                Piece.WhiteQueen, Board.ParseSquare("d2"));
            featureWeights[whiteQueenFeature] = quantization;
            NnueNetwork network = NnueNetwork.CreateV2ForValidation(
                hiddenSize,
                quantization,
                quantization,
                600,
                1,
                1,
                new short[hiddenSize],
                featureWeights,
                new int[1],
                new short[] { quantization, -quantization },
                new int[1],
                new short[] { quantization },
                -2048,
                new short[] { quantization });

            Position white = Position.FromFen("4k3/p7/8/8/8/8/3Q4/4K3 w - - 0 1");
            Position black = Position.FromFen("4k3/p7/8/8/8/8/3Q4/4K3 b - - 0 1");
            int[] whiteAccumulator = new int[hiddenSize];
            int[] blackAccumulator = new int[hiddenSize];
            Equal(300, network.Evaluate(white, whiteAccumulator, blackAccumulator),
                "NNUE v2 positive dense path");
            Equal(-300, network.Evaluate(black, whiteAccumulator, blackAccumulator),
                "NNUE v2 clipped dense path");

            string path = Path.Combine(
                Path.GetTempPath(), "kay-nnue-v2-" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                network.SaveForValidation(path);
                NnueNetwork loaded = NnueNetwork.Load(path);
                Equal(NnueNetwork.DenseFormatVersion, loaded.Version, "NNUE v2 format version");
                Equal(1, loaded.DenseSize1, "NNUE v2 first dense size");
                Equal(1, loaded.DenseSize2, "NNUE v2 second dense size");
                Equal(300, loaded.Evaluate(white, whiteAccumulator, blackAccumulator),
                    "NNUE v2 file round trip");
            }
            finally
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        }

        private static void NnueV3ZeroRelationsPreserveV2()
        {
            const int hiddenSize = 1;
            const int quantization = 64;
            short[] v2FeatureWeights = new short[NnueNetwork.HalfKpFeatureCount];
            int whiteQueenFeature = NnueNetwork.FeatureIndex(true, Board.ParseSquare("e1"),
                Piece.WhiteQueen, Board.ParseSquare("d2"));
            v2FeatureWeights[whiteQueenFeature] = quantization;
            short[] v3FeatureWeights = new short[NnueNetwork.FeatureCount];
            Array.Copy(v2FeatureWeights, v3FeatureWeights, v2FeatureWeights.Length);

            short[] dense1Weights = { quantization, -quantization };
            short[] dense2Weights = { quantization };
            short[] outputWeights = { quantization };
            NnueNetwork v2 = NnueNetwork.CreateV2ForValidation(
                hiddenSize, quantization, quantization, 600, 1, 1,
                new short[hiddenSize], v2FeatureWeights,
                new int[1], dense1Weights,
                new int[1], dense2Weights,
                -2048, outputWeights);
            NnueNetwork v3 = NnueNetwork.CreateV3ForValidation(
                hiddenSize, quantization, quantization, 600, 1, 1,
                new short[hiddenSize], v3FeatureWeights,
                new int[1], dense1Weights,
                new int[1], dense2Weights,
                -2048, outputWeights);

            string[] positions =
            {
                "4k3/p7/8/8/8/8/3Q4/4K3 w - - 0 1",
                "4k3/p7/8/8/8/8/3Q4/4K3 b - - 0 1",
                Board.StartFen,
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"
            };
            int[] whiteAccumulator = new int[hiddenSize];
            int[] blackAccumulator = new int[hiddenSize];
            for (int index = 0; index < positions.Length; ++index)
            {
                Position position = Position.FromFen(positions[index]);
                int expected = v2.Evaluate(position, whiteAccumulator, blackAccumulator);
                int actual = v3.Evaluate(position, whiteAccumulator, blackAccumulator);
                Equal(expected, actual, "zero-relation v3 parity sample " + index);
            }
        }

        private static void NnueV3RelationsRoundTripAndOrient()
        {
            const int relationWeight = 32;
            Equal(9216, NnueNetwork.RelationFeatureCount, "NNUE v3 relation dimensions");
            Equal(50176, NnueNetwork.FeatureCount, "NNUE v3 total feature dimensions");

            int targetSquare = Board.ParseSquare("d5");
            int attackFeature = NnueNetwork.RelationFeatureIndex(
                true, Piece.WhiteKnight, Piece.BlackQueen, targetSquare);
            int mirroredFeature = NnueNetwork.RelationFeatureIndex(
                false, Piece.BlackKnight, Piece.WhiteQueen, targetSquare ^ 56);
            Equal(attackFeature, mirroredFeature, "NNUE v3 mirrored relation index");

            NnueNetwork attackNetwork = CreateV3RelationProbe(attackFeature, relationWeight);
            Position attacked = Position.FromFen(
                "4k3/8/8/3q4/8/2N5/8/4K3 w - - 0 1");
            Position attackedBlackToMove = Position.FromFen(
                "4k3/8/8/3q4/8/2N5/8/4K3 b - - 0 1");
            Position mirrored = Position.FromFen(
                "4k3/8/2n5/8/3Q4/8/8/4K3 b - - 0 1");
            int[] whiteAccumulator = new int[1];
            int[] blackAccumulator = new int[1];
            Equal(300, attackNetwork.Evaluate(attacked, whiteAccumulator, blackAccumulator),
                "NNUE v3 enemy attack relation");
            Equal(-300, attackNetwork.Evaluate(attackedBlackToMove, whiteAccumulator, blackAccumulator),
                "NNUE v3 relation side-to-move orientation");
            Equal(300, attackNetwork.Evaluate(mirrored, whiteAccumulator, blackAccumulator),
                "NNUE v3 color-and-square mirror");

            Position duplicateAttack = Position.FromFen(
                "4k3/8/8/3q4/5N2/2N5/8/4K3 w - - 0 1");
            Equal(600, attackNetwork.Evaluate(duplicateAttack, whiteAccumulator, blackAccumulator),
                "NNUE v3 preserves duplicate edges per attacker");

            int defenseFeature = NnueNetwork.RelationFeatureIndex(
                true, Piece.WhiteKnight, Piece.WhiteRook, targetSquare);
            NnueNetwork defenseNetwork = CreateV3RelationProbe(defenseFeature, relationWeight);
            Position defended = Position.FromFen(
                "4k3/8/8/3R4/8/2N5/8/4K3 w - - 0 1");
            Equal(300, defenseNetwork.Evaluate(defended, whiteAccumulator, blackAccumulator),
                "NNUE v3 friendly defense relation");

            int kingTargetFeature = NnueNetwork.RelationFeatureIndex(
                true, Piece.WhiteRook, Piece.WhiteKing, Board.ParseSquare("e1"));
            NnueNetwork kingTargetNetwork = CreateV3RelationProbe(
                kingTargetFeature, relationWeight);
            Position kingDefended = Position.FromFen(
                "4k3/8/8/8/8/8/4R3/4K3 w - - 0 1");
            Equal(300, kingTargetNetwork.Evaluate(
                kingDefended, whiteAccumulator, blackAccumulator),
                "NNUE v3 relation includes king targets");

            string path = Path.Combine(
                Path.GetTempPath(), "kay-nnue-v3-" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                attackNetwork.SaveForValidation(path);
                NnueNetwork loaded = NnueNetwork.Load(path);
                Equal(NnueNetwork.FormatVersion, loaded.Version, "NNUE v3 format version");
                Equal(300, loaded.Evaluate(attacked, whiteAccumulator, blackAccumulator),
                    "NNUE v3 relation file round trip");
            }
            finally
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        }

        private static NnueNetwork CreateV3RelationProbe(int feature, int relationWeight)
        {
            const int quantization = 64;
            short[] featureWeights = new short[NnueNetwork.FeatureCount];
            featureWeights[feature] = (short)relationWeight;
            return NnueNetwork.CreateV3ForValidation(
                1,
                quantization,
                quantization,
                600,
                2,
                2,
                new short[1],
                featureWeights,
                new int[2],
                new short[]
                {
                    quantization, 0,
                    0, quantization
                },
                new int[2],
                new short[]
                {
                    quantization, 0,
                    0, quantization
                },
                0,
                new short[] { quantization, -quantization });
        }

        private static void NnueV3IncrementalEvaluationMatchesRefresh()
        {
            const int hiddenSize = 4;
            short[] featureWeights = new short[NnueNetwork.FeatureCount * hiddenSize];
            for (int index = 0; index < featureWeights.Length; ++index)
                featureWeights[index] = (short)((index * 11 + index / hiddenSize * 5) % 17 - 8);
            short[] dense1Weights = new short[3 * hiddenSize * 2];
            for (int index = 0; index < dense1Weights.Length; ++index)
                dense1Weights[index] = (short)((index * 7) % 9 - 4);
            short[] dense2Weights = new short[2 * 3];
            for (int index = 0; index < dense2Weights.Length; ++index)
                dense2Weights[index] = (short)((index * 5) % 7 - 3);
            NnueNetwork network = NnueNetwork.CreateV3ForValidation(
                hiddenSize,
                64,
                64,
                600,
                3,
                2,
                new short[] { 3, -2, 5, 1 },
                featureWeights,
                new int[] { 17, -11, 5 },
                dense1Weights,
                new int[] { -7, 13 },
                dense2Weights,
                19,
                new short[] { 3, -5 });

            string[] positions =
            {
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
                "4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1",
                "4k3/P7/8/8/8/8/7p/4K3 w - - 0 1"
            };

            for (int sample = 0; sample < positions.Length; ++sample)
            {
                Position position = Position.FromFen(positions[sample]);
                int[] parentWhite = new int[hiddenSize];
                int[] parentBlack = new int[hiddenSize];
                int[] parentWhiteRelations = new int[hiddenSize];
                int[] parentBlackRelations = new int[hiddenSize];
                int[] beforeKeys = new int[NnueNetwork.MaximumRelationKeys];
                int[] afterKeys = new int[NnueNetwork.MaximumRelationKeys];
                network.RefreshAccumulator(position, true, parentWhite);
                network.RefreshAccumulator(position, false, parentBlack);
                network.RefreshRelationAccumulators(
                    position, parentWhiteRelations, parentBlackRelations, afterKeys);
                Move[] moves = new Move[Position.MaximumMoves];
                int count = position.GenerateLegalMoves(moves);
                for (int moveIndex = 0; moveIndex < count; ++moveIndex)
                {
                    UndoState undo = position.MakeMove(moves[moveIndex]);
                    int[] incrementalWhite = new int[hiddenSize];
                    int[] incrementalBlack = new int[hiddenSize];
                    int[] incrementalWhiteRelations = new int[hiddenSize];
                    int[] incrementalBlackRelations = new int[hiddenSize];
                    int[] refreshedWhite = new int[hiddenSize];
                    int[] refreshedBlack = new int[hiddenSize];
                    int[] refreshedWhiteRelations = new int[hiddenSize];
                    int[] refreshedBlackRelations = new int[hiddenSize];
                    network.UpdateAccumulatorAfterMove(
                        position, undo, true, parentWhite, incrementalWhite);
                    network.UpdateAccumulatorAfterMove(
                        position, undo, false, parentBlack, incrementalBlack);
                    network.UpdateRelationAccumulatorsAfterMove(
                        position,
                        undo,
                        parentWhiteRelations,
                        parentBlackRelations,
                        incrementalWhiteRelations,
                        incrementalBlackRelations,
                        beforeKeys,
                        afterKeys,
                        new ulong[12]);
                    network.RefreshAccumulator(position, true, refreshedWhite);
                    network.RefreshAccumulator(position, false, refreshedBlack);
                    network.RefreshRelationAccumulators(
                        position,
                        refreshedWhiteRelations,
                        refreshedBlackRelations,
                        afterKeys);
                    EqualArrays(refreshedWhiteRelations, incrementalWhiteRelations,
                        "white NNUE v3 relation accumulator after "
                        + moves[moveIndex].ToUci());
                    EqualArrays(refreshedBlackRelations, incrementalBlackRelations,
                        "black NNUE v3 relation accumulator after "
                        + moves[moveIndex].ToUci());
                    int expected = network.EvaluateAccumulators(
                        position.WhiteToMove,
                        refreshedWhite,
                        refreshedBlack,
                        refreshedWhiteRelations,
                        refreshedBlackRelations,
                        new int[hiddenSize * 2],
                        new int[network.DenseSize1],
                        new int[network.DenseSize2]);
                    int actual = network.EvaluateAccumulators(
                        position.WhiteToMove,
                        incrementalWhite,
                        incrementalBlack,
                        incrementalWhiteRelations,
                        incrementalBlackRelations,
                        new int[hiddenSize * 2],
                        new int[network.DenseSize1],
                        new int[network.DenseSize2]);
                    Equal(expected, actual,
                        "NNUE v3 incremental evaluation after " + moves[moveIndex].ToUci());
                    position.UnmakeMove(undo);
                }

                NullUndoState nullUndo = position.MakeNullMove();
                int[] nullWhite = (int[])parentWhite.Clone();
                int[] nullBlack = (int[])parentBlack.Clone();
                int[] nullWhiteRelations = (int[])parentWhiteRelations.Clone();
                int[] nullBlackRelations = (int[])parentBlackRelations.Clone();
                int[] refreshedNullWhite = new int[hiddenSize];
                int[] refreshedNullBlack = new int[hiddenSize];
                int[] refreshedNullWhiteRelations = new int[hiddenSize];
                int[] refreshedNullBlackRelations = new int[hiddenSize];
                network.RefreshAccumulator(position, true, refreshedNullWhite);
                network.RefreshAccumulator(position, false, refreshedNullBlack);
                network.RefreshRelationAccumulators(
                    position,
                    refreshedNullWhiteRelations,
                    refreshedNullBlackRelations,
                    afterKeys);
                int nullExpected = network.EvaluateAccumulators(
                    position.WhiteToMove,
                    refreshedNullWhite,
                    refreshedNullBlack,
                    refreshedNullWhiteRelations,
                    refreshedNullBlackRelations,
                    new int[hiddenSize * 2],
                    new int[network.DenseSize1],
                    new int[network.DenseSize2]);
                int nullActual = network.EvaluateAccumulators(
                    position.WhiteToMove,
                    nullWhite,
                    nullBlack,
                    nullWhiteRelations,
                    nullBlackRelations,
                    new int[hiddenSize * 2],
                    new int[network.DenseSize1],
                    new int[network.DenseSize2]);
                Equal(nullExpected, nullActual, "NNUE v3 null-move evaluation sample " + sample);
                position.UnmakeNullMove(nullUndo);
            }
        }

        private static void NnueIncrementalAccumulatorsMatchRefresh()
        {
            const int hiddenSize = 4;
            short[] featureWeights = new short[NnueNetwork.HalfKpFeatureCount * hiddenSize];
            for (int index = 0; index < featureWeights.Length; ++index)
                featureWeights[index] = (short)((index * 17 + index / hiddenSize * 3) % 15 - 7);
            NnueNetwork network = NnueNetwork.CreateForValidation(
                hiddenSize,
                64,
                64,
                600,
                new short[] { 3, -2, 5, 1 },
                featureWeights,
                0,
                new short[hiddenSize * 2]);

            string[] positions =
            {
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
                "4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1",
                "4k3/P7/8/8/8/8/7p/4K3 w - - 0 1"
            };

            for (int sample = 0; sample < positions.Length; ++sample)
            {
                Position position = Position.FromFen(positions[sample]);
                int[] parentWhite = new int[hiddenSize];
                int[] parentBlack = new int[hiddenSize];
                network.RefreshAccumulator(position, true, parentWhite);
                network.RefreshAccumulator(position, false, parentBlack);
                Move[] moves = new Move[Position.MaximumMoves];
                int count = position.GenerateLegalMoves(moves);
                for (int moveIndex = 0; moveIndex < count; ++moveIndex)
                {
                    UndoState undo = position.MakeMove(moves[moveIndex]);
                    int[] incrementalWhite = new int[hiddenSize];
                    int[] incrementalBlack = new int[hiddenSize];
                    int[] refreshedWhite = new int[hiddenSize];
                    int[] refreshedBlack = new int[hiddenSize];
                    network.UpdateAccumulatorAfterMove(position, undo, true, parentWhite, incrementalWhite);
                    network.UpdateAccumulatorAfterMove(position, undo, false, parentBlack, incrementalBlack);
                    network.RefreshAccumulator(position, true, refreshedWhite);
                    network.RefreshAccumulator(position, false, refreshedBlack);
                    EqualArrays(refreshedWhite, incrementalWhite,
                        "white NNUE accumulator after " + moves[moveIndex].ToUci());
                    EqualArrays(refreshedBlack, incrementalBlack,
                        "black NNUE accumulator after " + moves[moveIndex].ToUci());
                    position.UnmakeMove(undo);
                }
            }
        }

        private static void ProductionHalfKaIndexesAreExact()
        {
            Equal(22528, HalfKAv2Hm.FeatureCount,
                "production HalfKAv2_hm feature dimensions");
            Equal(704, HalfKAv2Hm.PieceSquaresPerBucket,
                "production HalfKAv2_hm bucket width");
            Equal(32, HalfKAv2Hm.KingBucketCount,
                "production HalfKAv2_hm king buckets");

            int e1 = Board.ParseSquare("e1");
            int e2 = Board.ParseSquare("e2");
            int e7 = Board.ParseSquare("e7");
            int e8 = Board.ParseSquare("e8");
            Equal(21836, HalfKAv2Hm.FeatureIndex(
                true, e1, Piece.WhitePawn, e2), "white start pawn anchor");
            Equal(21940, HalfKAv2Hm.FeatureIndex(
                true, e1, Piece.BlackPawn, e7), "black start pawn anchor");
            Equal(22468, HalfKAv2Hm.FeatureIndex(
                true, e1, Piece.WhiteKing, e1), "white start king anchor");
            Equal(22524, HalfKAv2Hm.FeatureIndex(
                true, e1, Piece.BlackKing, e8), "black start king anchor");

            Equal(21836, HalfKAv2Hm.FeatureIndex(
                false, e8, Piece.BlackPawn, e7), "black perspective own pawn anchor");
            Equal(21940, HalfKAv2Hm.FeatureIndex(
                false, e8, Piece.WhitePawn, e2), "black perspective enemy pawn anchor");
            Equal(22468, HalfKAv2Hm.FeatureIndex(
                false, e8, Piece.BlackKing, e8), "black perspective own king anchor");
            Equal(22524, HalfKAv2Hm.FeatureIndex(
                false, e8, Piece.WhiteKing, e1), "black perspective enemy king anchor");

            Equal(
                HalfKAv2Hm.FeatureIndex(true, e1, Piece.WhitePawn, e2),
                HalfKAv2Hm.FeatureIndex(
                    true,
                    Board.ParseSquare("d1"),
                    Piece.WhitePawn,
                    Board.ParseSquare("d2")),
                "horizontal king orientation");

            bool[] covered = new bool[HalfKAv2Hm.FeatureCount];
            int coveredCount = 0;
            for (int kingSquare = 0; kingSquare < 64; ++kingSquare)
            {
                for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
                {
                    for (int pieceSquare = 0; pieceSquare < 64; ++pieceSquare)
                    {
                        int feature = HalfKAv2Hm.FeatureIndex(
                            true, kingSquare, (Piece)pieceIndex, pieceSquare);
                        if (!covered[feature])
                        {
                            covered[feature] = true;
                            ++coveredCount;
                        }
                    }
                }
            }
            Equal(HalfKAv2Hm.FeatureCount, coveredCount,
                "every production HalfKAv2_hm index is reachable");
            True(covered[0], "first production HalfKAv2_hm index");
            True(covered[HalfKAv2Hm.FeatureCount - 1],
                "last production HalfKAv2_hm index");
        }

        private static void ProductionHalfKaSymmetryAndEnumeration()
        {
            for (int kingSquare = 0; kingSquare < 64; ++kingSquare)
            {
                for (int pieceIndex = 0; pieceIndex < 12; ++pieceIndex)
                {
                    Piece piece = (Piece)pieceIndex;
                    Piece colorSwapped = pieceIndex < 6
                        ? (Piece)(pieceIndex + 6)
                        : (Piece)(pieceIndex - 6);
                    for (int pieceSquare = 0; pieceSquare < 64; ++pieceSquare)
                    {
                        Equal(
                            HalfKAv2Hm.FeatureIndex(
                                true, kingSquare, piece, pieceSquare),
                            HalfKAv2Hm.FeatureIndex(
                                false,
                                kingSquare ^ 56,
                                colorSwapped,
                                pieceSquare ^ 56),
                            "production HalfKAv2_hm color symmetry");
                    }
                }
            }

            Position start = Position.FromFen(Board.StartFen);
            int[] whiteFeatures = new int[HalfKAv2Hm.MaximumActiveFeatures];
            int[] blackFeatures = new int[HalfKAv2Hm.MaximumActiveFeatures];
            Equal(32, HalfKAv2Hm.EnumerateActiveFeatures(
                start, true, whiteFeatures), "white start feature count");
            Equal(32, HalfKAv2Hm.EnumerateActiveFeatures(
                start, false, blackFeatures), "black start feature count");
            EqualIntSets(whiteFeatures, blackFeatures,
                "start features are color and rank symmetric");

            True(Array.IndexOf(whiteFeatures, 22468) >= 0,
                "enumeration includes the perspective king");
            True(Array.IndexOf(whiteFeatures, 22524) >= 0,
                "enumeration includes the opposing king");
            Equal(2, CountKingChannelFeatures(whiteFeatures),
                "enumeration includes exactly two king channel features");
        }

        private static void ProductionNnueLazyDeltasMatchRefresh()
        {
            const int hiddenSize = 37;
            ProductionNnueNetwork network = CreateProductionNetwork(hiddenSize);
            ProductionNnueAccumulatorStack stack = new ProductionNnueAccumulatorStack(
                network, 32, ProductionNnueExecutionMode.Auto);
            Position position = Position.FromFen(Board.StartFen);
            stack.Reset(position);

            string[] line =
            {
                "e2e4", "e7e5", "g1f3", "b8c6", "f1b5",
                "a7a6", "b5a4", "g8f6", "e1g1", "f8e7"
            };
            UndoState[] undos = new UndoState[line.Length];
            for (int index = 0; index < line.Length; ++index)
            {
                Move move = ParseMove(position, line[index]);
                undos[index] = position.MakeMove(move);
                stack.PushMove(position, undos[index]);
            }

            AssertProductionStackMatchesRefresh(
                network, stack, position, "fully deferred opening line");
            for (int index = line.Length - 1; index >= 0; --index)
            {
                stack.Pop();
                position.UnmakeMove(undos[index]);
                AssertProductionStackMatchesRefresh(
                    network, stack, position, "lazy pop after " + line[index]);
            }

            Move firstBranchMove = ParseMove(position, "e2e4");
            UndoState firstBranchUndo = position.MakeMove(firstBranchMove);
            stack.PushMove(position, firstBranchUndo);
            stack.EnsureCurrent(position);
            Position wrongPosition = Position.FromFen(Board.StartFen);
            ThrowsInvalidOperation(delegate
            {
                stack.CopyCurrentAccumulator(wrongPosition, true, new short[hiddenSize]);
            });
            stack.Pop();
            position.UnmakeMove(firstBranchUndo);

            Move secondBranchMove = ParseMove(position, "d2d4");
            UndoState secondBranchUndo = position.MakeMove(secondBranchMove);
            stack.PushMove(position, secondBranchUndo);
            AssertProductionStackMatchesRefresh(
                network, stack, position, "reused ply on a different branch");
            stack.Pop();
            position.UnmakeMove(secondBranchUndo);
        }

        private static void ProductionNnueSpecialMovesMatchRefresh()
        {
            ProductionNnueNetwork network = CreateProductionNetwork(41);
            AssertProductionMoveMatchesRefresh(
                network,
                "4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1",
                "e5d6",
                "en passant with two removed features");
            AssertProductionMoveMatchesRefresh(
                network,
                "4k2r/6P1/8/8/8/8/8/4K3 w - - 0 1",
                "g7h8q",
                "capture promotion with two removed features");
            AssertProductionMoveMatchesRefresh(
                network,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "a7a8q",
                "quiet queen promotion replaces the pawn feature");
            AssertProductionMoveMatchesRefresh(
                network,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "a7a8r",
                "quiet rook promotion replaces the pawn feature");
            AssertProductionMoveMatchesRefresh(
                network,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "a7a8b",
                "quiet bishop promotion replaces the pawn feature");
            AssertProductionMoveMatchesRefresh(
                network,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "a7a8n",
                "quiet knight promotion replaces the pawn feature");
            AssertProductionMoveMatchesRefresh(
                network,
                "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1",
                "e1g1",
                "white kingside castling refreshes own king perspective and updates the other");
            AssertProductionMoveMatchesRefresh(
                network,
                "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1",
                "e1c1",
                "white queenside castling refreshes own king perspective and updates the other");
            AssertProductionMoveMatchesRefresh(
                network,
                "r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1",
                "e8g8",
                "black kingside castling refreshes own king perspective and updates the other");
            AssertProductionMoveMatchesRefresh(
                network,
                "r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1",
                "e8c8",
                "black queenside castling refreshes own king perspective and updates the other");
            AssertProductionMoveMatchesRefresh(
                network,
                "4k3/8/8/8/8/8/8/3nK3 w - - 0 1",
                "e1d1",
                "own king capture refreshes its bucket");
        }

        private static void ProductionNnueNullMovePreservesAccumulators()
        {
            const int hiddenSize = 29;
            ProductionNnueNetwork network = CreateProductionNetwork(hiddenSize);
            ProductionNnueAccumulatorStack stack = new ProductionNnueAccumulatorStack(
                network, 8, ProductionNnueExecutionMode.Auto);
            Position position = Position.FromFen(
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
            stack.Reset(position);
            short[] rootWhite = new short[hiddenSize];
            short[] rootBlack = new short[hiddenSize];
            stack.CopyCurrentAccumulator(position, true, rootWhite);
            stack.CopyCurrentAccumulator(position, false, rootBlack);

            NullUndoState undo = position.MakeNullMove();
            stack.PushNull(position, undo);
            short[] nullWhite = new short[hiddenSize];
            short[] nullBlack = new short[hiddenSize];
            stack.CopyCurrentAccumulator(position, true, nullWhite);
            stack.CopyCurrentAccumulator(position, false, nullBlack);
            EqualArrays(rootWhite, nullWhite, "white production NNUE null delta");
            EqualArrays(rootBlack, nullBlack, "black production NNUE null delta");
            AssertProductionStackMatchesRefresh(
                network, stack, position, "null move full refresh parity");

            stack.Pop();
            position.UnmakeNullMove(undo);
            short[] restoredWhite = new short[hiddenSize];
            short[] restoredBlack = new short[hiddenSize];
            stack.CopyCurrentAccumulator(position, true, restoredWhite);
            stack.CopyCurrentAccumulator(position, false, restoredBlack);
            EqualArrays(rootWhite, restoredWhite, "white production NNUE null pop");
            EqualArrays(rootBlack, restoredBlack, "black production NNUE null pop");
        }

        private static void ProductionNnueExecutionModesMatchScalar()
        {
            int[] widths = { 16, 37, 128, 1024 };
            Position[] positions =
            {
                Position.FromFen(Board.StartFen),
                Position.FromFen(
                    "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"),
                Position.FromFen("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1")
            };
            for (int index = 0; index < widths.Length; ++index)
                AssertProductionExecutionModesForWidth(widths[index], positions);
        }

        private static void AssertProductionExecutionModesForWidth(
            int hiddenSize,
            Position[] positions)
        {
            ProductionNnueNetwork network = CreateSparseOverflowProductionNetwork(
                hiddenSize, positions);
            Equal((long)HalfKAv2Hm.FeatureCount * hiddenSize * sizeof(short),
                network.FeatureWeightBytes,
                "production NNUE compact weight bytes at H" + hiddenSize);
            Equal((long)hiddenSize * sizeof(short), network.BiasBytes,
                "production NNUE compact bias bytes at H" + hiddenSize);

            ProductionNnueExecutionMode[] modes =
            {
                ProductionNnueExecutionMode.Auto,
                ProductionNnueExecutionMode.Vector,
                ProductionNnueExecutionMode.Sse2,
                ProductionNnueExecutionMode.Avx2
            };
            int[] scratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
            for (int sample = 0; sample < positions.Length; ++sample)
            {
                for (int side = 0; side < 2; ++side)
                {
                    bool perspectiveWhite = side == 0;
                    short[] expected = new short[hiddenSize];
                    network.RefreshAccumulator(
                        positions[sample], perspectiveWhite, expected, 0, scratch,
                        ProductionNnueExecutionMode.Scalar);
                    for (int modeIndex = 0; modeIndex < modes.Length; ++modeIndex)
                    {
                        ProductionNnueExecutionMode mode = modes[modeIndex];
                        if (!ProductionNnueNetwork.IsExecutionModeSupported(mode))
                            continue;
                        short[] actual = new short[hiddenSize];
                        network.RefreshAccumulator(
                            positions[sample], perspectiveWhite, actual, 0, scratch, mode);
                        EqualArrays(expected, actual,
                            "production NNUE " + mode + " refresh H" + hiddenSize
                            + " sample " + sample + " side " + side);
                    }
                }
            }

            int[] startFeatures = new int[HalfKAv2Hm.MaximumActiveFeatures];
            int startFeatureCount = HalfKAv2Hm.EnumerateActiveFeatures(
                positions[0], true, startFeatures);
            short[] overflowProbe = new short[hiddenSize];
            network.RefreshAccumulator(
                positions[0], true, overflowProbe, 0, scratch,
                ProductionNnueExecutionMode.Scalar);
            Equal(unchecked((short)(30000 + startFeatureCount * 30000)),
                overflowProbe[0], "production NNUE defined int16 overflow H" + hiddenSize);

            short[] scalarRemoved = CreateProductionAccumulatorSeed(hiddenSize);
            network.ApplyFeature(
                scalarRemoved, 0, startFeatures[0], -1,
                ProductionNnueExecutionMode.Scalar);
            for (int modeIndex = 0; modeIndex < modes.Length; ++modeIndex)
            {
                ProductionNnueExecutionMode mode = modes[modeIndex];
                if (!ProductionNnueNetwork.IsExecutionModeSupported(mode))
                    continue;
                short[] actual = CreateProductionAccumulatorSeed(hiddenSize);
                network.ApplyFeature(actual, 0, startFeatures[0], -1, mode);
                EqualArrays(scalarRemoved, actual,
                    "production NNUE " + mode + " subtract H" + hiddenSize);
            }

            ProductionNnueAccumulatorStack stack = new ProductionNnueAccumulatorStack(
                network, 128, ProductionNnueExecutionMode.Auto);
            Equal((long)129 * 2 * hiddenSize * sizeof(short), stack.AccumulatorBytes,
                "production NNUE stack bytes at H" + hiddenSize);
        }

        private static void ProductionNnueRandomLegalStatesMatchRefresh()
        {
            ProductionNnueStressResult result = RunProductionNnueRandomizedValidation(512);
            Equal(512, result.UniquePositionStates,
                "bounded production NNUE random state count");
            Equal(1024L, result.AccumulatorComparisons,
                "bounded production NNUE perspective comparisons");
            Equal(0L, result.MismatchCount,
                "bounded production NNUE random mismatches");
            True(result.EnPassantMoves > 0, "stress prelude covers en passant");
            True(result.QuietPromotions > 0, "stress prelude covers quiet promotion");
            True(result.CapturePromotions > 0, "stress prelude covers capture promotion");
            True(result.QueenPromotions > 0, "stress prelude covers queen promotion");
            True(result.RookPromotions > 0, "stress prelude covers rook promotion");
            True(result.BishopPromotions > 0, "stress prelude covers bishop promotion");
            True(result.KnightPromotions > 0, "stress prelude covers knight promotion");
            True(result.WhiteKingSideCastles > 0, "stress prelude covers white O-O");
            True(result.WhiteQueenSideCastles > 0, "stress prelude covers white O-O-O");
            True(result.BlackKingSideCastles > 0, "stress prelude covers black O-O");
            True(result.BlackQueenSideCastles > 0, "stress prelude covers black O-O-O");
            True(result.NullMoves > 0, "stress prelude covers null move");
            True(result.PopCount > 0 && result.BranchCount > 0,
                "stress prelude covers pop and branch reuse");
        }

        private static void KaypSyntheticFileAndHeadMatchFrozenContract()
        {
            byte[] fixture = BuildKaypSyntheticFixture();
            Equal(KaypNetwork.FileBytes, fixture.Length, "KAYP frozen file length");
            Equal(
                "462f19d00cbcba804b27e29e005a65dac7d9192ea4906ddbf32696302925dc7b",
                Sha256Hex(fixture),
                "KAYP frozen complete file digest");
            byte[] trailer = new byte[KaypNetwork.ChecksumBytes];
            Buffer.BlockCopy(
                fixture,
                KaypNetwork.ChecksumOffset,
                trailer,
                0,
                trailer.Length);
            Equal(
                "205d78765bd9b1bd8dba837538f6cf80ca2484b0ac86ed7614235a8ef2c06d95",
                BytesToHex(trailer),
                "KAYP frozen embedded checksum");

            KaypNetwork network = KaypNetwork.LoadForValidation(fixture);
            Equal(6490400L, network.ParameterBytes, "KAYP retained native parameters");
            True(network.ParameterBytes <= 7L * 1024L * 1024L,
                "KAYP retained parameters stay under seven MiB");
            Equal(6556416, KaypNetwork.ManagedLoaderArrayPayloadUpperBound,
                "KAYP streaming loader peak array payload bound");
            True(KaypNetwork.ManagedLoaderArrayPayloadUpperBound
                    <= 16L * 1024L * 1024L,
                "KAYP streaming loader array payload stays under sixteen MiB");
            Equal(
                "9b2451a96310902802265baba94b6a724cbe3cfac7319236d05c6841f5ccabb7",
                BytesToHex(KaypNetwork.CopyCompiledFeatureSchemaSha256()),
                "KAYP compiled feature schema digest");
            using (SHA256 descriptorSha = SHA256.Create())
            {
                Equal(
                    "9b2451a96310902802265baba94b6a724cbe3cfac7319236d05c6841f5ccabb7",
                    BytesToHex(descriptorSha.ComputeHash(Encoding.ASCII.GetBytes(
                        KaypNetwork.FeatureSchemaDescriptor))),
                    "KAYP compiled feature schema descriptor");
            }
            Equal(
                "92a1fb75851ed614abedacd7d658a0330a3aca245b024f04bcb22401d89f235d",
                BytesToHex(network.CopyCampaignConfigurationSha256()),
                "KAYP campaign provenance");
            AssertKaypSyntheticProvenanceAudit(network);

            AssertKaypSyntheticOracle(
                network,
                "4k3/8/8/8/8/8/P7/4K3 w - - 0 1",
                14208L,
                16320L,
                30528L,
                2);
            AssertKaypSyntheticOracle(
                network,
                "4k3/8/8/8/8/8/P7/4K3 b - - 0 1",
                -4032L,
                -16320L,
                -20352L,
                -1);
            AssertKaypSyntheticOracle(
                network,
                "4k3/p7/8/8/8/8/8/4K3 b - - 0 1",
                14208L,
                16320L,
                30528L,
                2);

            Equal(0, KaypNetwork.RoundAndClampForValidation(8159),
                "KAYP positive below half");
            Equal(1, KaypNetwork.RoundAndClampForValidation(8160),
                "KAYP positive exact half away from zero");
            Equal(0, KaypNetwork.RoundAndClampForValidation(-8159),
                "KAYP negative below half");
            Equal(-1, KaypNetwork.RoundAndClampForValidation(-8160),
                "KAYP negative exact half away from zero");
            Equal(20000, KaypNetwork.RoundAndClampForValidation(long.MaxValue),
                "KAYP positive long endpoint clamps without overflow");
            Equal(-20000, KaypNetwork.RoundAndClampForValidation(long.MinValue),
                "KAYP negative long endpoint clamps without overflow");
        }

        private static void KaypLoaderRejectsMalformedFiles()
        {
            byte[] fixture = BuildKaypSyntheticFixture();
            int[] fixedOffsets =
            {
                0, 4, 6, 8, 12, 16, 20, 24, 28, 30, 32, 33, 34, 35,
                36, 37, 38, 40, 42, 43, 44, 45, 46, 48, 49, 50, 52, 54,
                56, 58, 60, 61, 62, 64, 96, 128, 160, 192, 224,
                KaypNetwork.TransformerBiasOffset,
                KaypNetwork.TransformerWeightOffset,
                KaypNetwork.PsqtWeightOffset,
                KaypNetwork.HeadBiasOffset,
                KaypNetwork.HeadWeightOffset,
                KaypNetwork.ChecksumOffset
            };
            for (int index = 0; index < fixedOffsets.Length; ++index)
            {
                byte[] corrupt = (byte[])fixture.Clone();
                corrupt[fixedOffsets[index]] ^= 1;
                ThrowsInvalidData(delegate { KaypNetwork.LoadForValidation(corrupt); });
            }

            for (int offset = 64; offset < KaypNetwork.HeaderBytes; offset += 32)
            {
                byte[] emptyProvenance = (byte[])fixture.Clone();
                Array.Clear(emptyProvenance, offset, 32);
                RewriteKaypChecksum(emptyProvenance);
                ThrowsInvalidData(delegate
                {
                    KaypNetwork.LoadForValidation(emptyProvenance);
                });
            }

            byte[] truncated = new byte[fixture.Length - 1];
            Buffer.BlockCopy(fixture, 0, truncated, 0, truncated.Length);
            ThrowsInvalidData(delegate { KaypNetwork.LoadForValidation(truncated); });
            byte[] trailing = new byte[fixture.Length + 1];
            Buffer.BlockCopy(fixture, 0, trailing, 0, fixture.Length);
            ThrowsInvalidData(delegate { KaypNetwork.LoadForValidation(trailing); });
            using (ChunkedReadStream stream = new ChunkedReadStream(fixture, 17))
            {
                KaypNetwork loaded = KaypNetwork.Load(stream);
                Equal(6490400L, loaded.ParameterBytes,
                    "KAYP nonseekable short reads are accepted exactly");
            }
        }

        private static void KaypHeadExecutionModesAndAllocations()
        {
            const int cases = 4096;
            ulong random = 0x4B4159505F483132UL;
            short[] white = new short[KaypNetwork.HiddenSize];
            short[] black = new short[KaypNetwork.HiddenSize];
            long[] whitePsqt = new long[KaypNetwork.PsqtBucketCount];
            long[] blackPsqt = new long[KaypNetwork.PsqtBucketCount];
            int[] biases = new int[KaypNetwork.MaterialBucketCount];
            short[] weights = new short[
                KaypNetwork.MaterialBucketCount * KaypNetwork.HeadInputCount];
            byte[] inputs = new byte[KaypNetwork.HeadInputCount];
            short[] widened = new short[KaypNetwork.HeadInputCount];
            ProductionNnueExecutionMode[] modes =
            {
                ProductionNnueExecutionMode.Auto,
                ProductionNnueExecutionMode.Vector,
                ProductionNnueExecutionMode.Sse2,
                ProductionNnueExecutionMode.Avx2
            };

            using (SHA256 digest = SHA256.Create())
            using (MemoryStream canonical = new MemoryStream())
            {
                for (int sample = 0; sample < cases; ++sample)
                {
                    FillKaypHeadCase(
                        sample,
                        ref random,
                        white,
                        black,
                        whitePsqt,
                        blackPsqt,
                        biases,
                        weights,
                        out int pieceCount,
                        out bool whiteToMove);
                    KaypEvaluationResult expected = KaypNetwork.EvaluateHeadForValidation(
                        white,
                        black,
                        whitePsqt,
                        blackPsqt,
                        whiteToMove,
                        pieceCount,
                        biases,
                        weights,
                        ProductionNnueExecutionMode.Scalar,
                        inputs,
                        widened);
                    WriteUInt32(canonical, (uint)sample);
                    canonical.WriteByte(whiteToMove ? (byte)1 : (byte)0);
                    canonical.WriteByte(expected.Centipawns < 0 ? (byte)1 : (byte)0);
                    canonical.WriteByte((byte)pieceCount);
                    WriteInt64(canonical, expected.RawHead);
                    WriteInt64(canonical, expected.RawPsqt);
                    WriteInt64(canonical, expected.RawScore);
                    WriteInt32(canonical, expected.Centipawns);
                    canonical.Write(inputs, 0, inputs.Length);

                    for (int modeIndex = 0; modeIndex < modes.Length; ++modeIndex)
                    {
                        ProductionNnueExecutionMode mode = modes[modeIndex];
                        if (!ProductionNnueNetwork.IsExecutionModeSupported(mode))
                            continue;
                        KaypEvaluationResult actual =
                            KaypNetwork.EvaluateHeadForValidation(
                                white,
                                black,
                                whitePsqt,
                                blackPsqt,
                                whiteToMove,
                                pieceCount,
                                biases,
                                weights,
                                mode,
                                inputs,
                                widened);
                        Equal(expected.RawHead, actual.RawHead,
                            "KAYP " + mode + " head parity case " + sample);
                        Equal(expected.RawPsqt, actual.RawPsqt,
                            "KAYP " + mode + " PSQT parity case " + sample);
                        Equal(expected.RawScore, actual.RawScore,
                            "KAYP " + mode + " raw parity case " + sample);
                        Equal(expected.Centipawns, actual.Centipawns,
                            "KAYP " + mode + " score parity case " + sample);
                    }
                }
                canonical.Position = 0;
                Equal(
                    "cbb836fb5e0262fe2b0714524d24ce01e64d76db49ed7953e3d8b97a15abf13c",
                    BytesToHex(digest.ComputeHash(canonical)),
                    "KAYP Python C# 4096 case stream digest");
            }

            KaypNetwork network = KaypNetwork.LoadForValidation(
                BuildKaypSyntheticFixture());
            Position position = Position.FromFen(
                "4k3/8/8/8/8/8/P7/4K3 w - - 0 1");
            short[] whiteAccumulator = new short[KaypNetwork.HiddenSize];
            short[] blackAccumulator = new short[KaypNetwork.HiddenSize];
            long[] whiteAccumulatorPsqt = new long[KaypNetwork.PsqtBucketCount];
            long[] blackAccumulatorPsqt = new long[KaypNetwork.PsqtBucketCount];
            network.RefreshAccumulator(
                position,
                true,
                whiteAccumulator,
                whiteAccumulatorPsqt,
                ProductionNnueExecutionMode.Auto);
            network.RefreshAccumulator(
                position,
                false,
                blackAccumulator,
                blackAccumulatorPsqt,
                ProductionNnueExecutionMode.Auto);
            for (int warmup = 0; warmup < 100; ++warmup)
            {
                network.EvaluateAccumulators(
                    position,
                    whiteAccumulator,
                    blackAccumulator,
                    whiteAccumulatorPsqt,
                    blackAccumulatorPsqt,
                    ProductionNnueExecutionMode.Auto);
            }
#if NET8_0_OR_GREATER
            long before = GC.GetAllocatedBytesForCurrentThread();
            int aggregate = 0;
            for (int iteration = 0; iteration < 10000; ++iteration)
            {
                aggregate += network.EvaluateAccumulators(
                    position,
                    whiteAccumulator,
                    blackAccumulator,
                    whiteAccumulatorPsqt,
                    blackAccumulatorPsqt,
                    ProductionNnueExecutionMode.Auto);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Equal(20000, aggregate, "KAYP allocation loop score aggregate");
            Equal(0L, allocated, "KAYP warmed per inference allocation");
#endif
        }

        private static void KaypIncrementalStateMatchesRefresh()
        {
            KaypNetwork network = CreateDenseKaypValidationNetwork();
            KaypAccumulatorStack stack = new KaypAccumulatorStack(
                network, 128, ProductionNnueExecutionMode.Auto);
            Equal(89264L, stack.RetainedArrayPayloadBytes,
                "KAYP 129 ply retained state array payload bytes");
            True(stack.RetainedArrayPayloadBytes <= 96L * 1024L,
                "KAYP 129 ply retained state arrays stay under 96 KiB");
            Position position = Position.FromFen(Board.StartFen);
            stack.Reset(position);
            ulong random = 0x91E10DA5C79E7B1DUL;
            Move[] moves = new Move[Position.MaximumMoves];
            short[] expectedWhite = new short[KaypNetwork.HiddenSize];
            short[] expectedBlack = new short[KaypNetwork.HiddenSize];
            short[] actualWhite = new short[KaypNetwork.HiddenSize];
            short[] actualBlack = new short[KaypNetwork.HiddenSize];
            long[] expectedWhitePsqt = new long[KaypNetwork.PsqtBucketCount];
            long[] expectedBlackPsqt = new long[KaypNetwork.PsqtBucketCount];
            long[] actualWhitePsqt = new long[KaypNetwork.PsqtBucketCount];
            long[] actualBlackPsqt = new long[KaypNetwork.PsqtBucketCount];
            int[] scratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
            HashSet<ulong> unique = new HashSet<ulong>();
            int comparisons = 0;

            AssertKaypTargetedTransitions(
                network,
                stack,
                expectedWhite,
                expectedBlack,
                expectedWhitePsqt,
                expectedBlackPsqt,
                actualWhite,
                actualBlack,
                actualWhitePsqt,
                actualBlackPsqt,
                scratch);
            position = Position.FromFen(Board.StartFen);
            stack.Reset(position);

            while (unique.Count < 100000)
            {
                if (unique.Add(position.Key))
                {
                    network.RefreshAccumulator(
                        position,
                        true,
                        expectedWhite,
                        0,
                        expectedWhitePsqt,
                        0,
                        scratch,
                        ProductionNnueExecutionMode.Scalar);
                    network.RefreshAccumulator(
                        position,
                        false,
                        expectedBlack,
                        0,
                        expectedBlackPsqt,
                        0,
                        scratch,
                        ProductionNnueExecutionMode.Scalar);
                    stack.CopyCurrentState(
                        position, true, actualWhite, actualWhitePsqt);
                    stack.CopyCurrentState(
                        position, false, actualBlack, actualBlackPsqt);
                    EqualArrays(expectedWhite, actualWhite,
                        "KAYP 100k white transformer refresh parity");
                    EqualArrays(expectedBlack, actualBlack,
                        "KAYP 100k black transformer refresh parity");
                    EqualArrays(expectedWhitePsqt, actualWhitePsqt,
                        "KAYP 100k white PSQT refresh parity");
                    EqualArrays(expectedBlackPsqt, actualBlackPsqt,
                        "KAYP 100k black PSQT refresh parity");
                    stack.EvaluateCurrent(position);
                    comparisons += 2;
                }

                int count = position.GenerateLegalMoves(moves);
                if (count == 0 || position.HalfmoveClock >= 120
                    || stack.CurrentPly >= 120)
                {
                    position = Position.FromFen(Board.StartFen);
                    stack.Reset(position);
                    continue;
                }
                Move move = moves[(int)(NextRandom(ref random) % (ulong)count)];
                UndoState undo = position.MakeMove(move);
                stack.PushMove(position, undo);
            }
            Equal(100000, unique.Count, "KAYP incremental unique state count");
            Equal(200000, comparisons, "KAYP incremental perspective comparisons");
        }

        private static KaypNetwork CreateDenseKaypValidationNetwork()
        {
            short[] biases = new short[KaypNetwork.HiddenSize];
            short[] transformerWeights = new short[checked(
                HalfKAv2Hm.FeatureCount * KaypNetwork.HiddenSize)];
            int[] psqtWeights = new int[checked(
                HalfKAv2Hm.FeatureCount * KaypNetwork.PsqtBucketCount)];
            int[] headBiases = new int[KaypNetwork.MaterialBucketCount];
            short[] headWeights = new short[checked(
                KaypNetwork.MaterialBucketCount * KaypNetwork.HeadInputCount)];
            for (int neuron = 0; neuron < biases.Length; ++neuron)
                biases[neuron] = unchecked((short)(neuron * 997 + 123));
            for (int feature = 0; feature < HalfKAv2Hm.FeatureCount; ++feature)
            {
                int transformerOffset = feature * KaypNetwork.HiddenSize;
                for (int neuron = 0; neuron < KaypNetwork.HiddenSize; ++neuron)
                {
                    transformerWeights[transformerOffset + neuron] =
                        unchecked((short)(feature * 313 + neuron * 1709 + 12345));
                }
                int psqtOffset = feature * KaypNetwork.PsqtBucketCount;
                for (int bucket = 0; bucket < KaypNetwork.PsqtBucketCount; ++bucket)
                {
                    int value = unchecked(
                        feature * 104729 + bucket * 13007 + 8191);
                    psqtWeights[psqtOffset + bucket] = value == 0 ? 1 : value;
                }
            }
            for (int bucket = 0; bucket < KaypNetwork.MaterialBucketCount; ++bucket)
            {
                headBiases[bucket] = unchecked(bucket * 0x1020304 + 0x556677);
                int offset = bucket * KaypNetwork.HeadInputCount;
                for (int input = 0; input < KaypNetwork.HeadInputCount; ++input)
                {
                    headWeights[offset + input] = unchecked((short)(
                        bucket * 7919 + input * 1543 + 37));
                }
            }
            return KaypNetwork.CreateForValidation(
                biases,
                transformerWeights,
                psqtWeights,
                headBiases,
                headWeights);
        }

        private static void AssertKaypTargetedTransitions(
            KaypNetwork network,
            KaypAccumulatorStack stack,
            short[] expectedWhite,
            short[] expectedBlack,
            long[] expectedWhitePsqt,
            long[] expectedBlackPsqt,
            short[] actualWhite,
            short[] actualBlack,
            long[] actualWhitePsqt,
            long[] actualBlackPsqt,
            int[] scratch)
        {
            string[] fens =
            {
                "4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1",
                "4k2r/6P1/8/8/8/8/8/4K3 w - - 0 1",
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1",
                "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1",
                "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1",
                "r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1",
                "r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1",
                "4k3/8/8/8/8/8/8/3nK3 w - - 0 1"
            };
            string[] moves =
            {
                "e5d6", "g7h8q", "a7a8q", "a7a8r", "a7a8b", "a7a8n",
                "e1g1", "e1c1", "e8g8", "e8c8", "e1d1"
            };
            for (int index = 0; index < fens.Length; ++index)
            {
                Position position = Position.FromFen(fens[index]);
                stack.Reset(position);
                AssertKaypStackMatchesRefresh(
                    network,
                    stack,
                    position,
                    expectedWhite,
                    expectedBlack,
                    expectedWhitePsqt,
                    expectedBlackPsqt,
                    actualWhite,
                    actualBlack,
                    actualWhitePsqt,
                    actualBlackPsqt,
                    scratch,
                    "KAYP targeted root " + moves[index]);
                Move move = ParseMove(position, moves[index]);
                UndoState undo = position.MakeMove(move);
                stack.PushMove(position, undo);
                AssertKaypStackMatchesRefresh(
                    network,
                    stack,
                    position,
                    expectedWhite,
                    expectedBlack,
                    expectedWhitePsqt,
                    expectedBlackPsqt,
                    actualWhite,
                    actualBlack,
                    actualWhitePsqt,
                    actualBlackPsqt,
                    scratch,
                    "KAYP targeted child " + moves[index]);
                stack.Pop();
                position.UnmakeMove(undo);
                AssertKaypStackMatchesRefresh(
                    network,
                    stack,
                    position,
                    expectedWhite,
                    expectedBlack,
                    expectedWhitePsqt,
                    expectedBlackPsqt,
                    actualWhite,
                    actualBlack,
                    actualWhitePsqt,
                    actualBlackPsqt,
                    scratch,
                    "KAYP targeted pop " + moves[index]);
            }

            Position nullPosition = Position.FromFen(
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
            stack.Reset(nullPosition);
            NullUndoState nullUndo = nullPosition.MakeNullMove();
            stack.PushNull(nullPosition, nullUndo);
            AssertKaypStackMatchesRefresh(
                network,
                stack,
                nullPosition,
                expectedWhite,
                expectedBlack,
                expectedWhitePsqt,
                expectedBlackPsqt,
                actualWhite,
                actualBlack,
                actualWhitePsqt,
                actualBlackPsqt,
                scratch,
                "KAYP null transition");
            stack.Pop();
            nullPosition.UnmakeNullMove(nullUndo);

            Position branch = Position.FromFen(Board.StartFen);
            stack.Reset(branch);
            Move first = ParseMove(branch, "e2e4");
            UndoState firstUndo = branch.MakeMove(first);
            stack.PushMove(branch, firstUndo);
            stack.EnsureCurrent(branch);
            stack.Pop();
            branch.UnmakeMove(firstUndo);
            Move second = ParseMove(branch, "d2d4");
            UndoState secondUndo = branch.MakeMove(second);
            stack.PushMove(branch, secondUndo);
            AssertKaypStackMatchesRefresh(
                network,
                stack,
                branch,
                expectedWhite,
                expectedBlack,
                expectedWhitePsqt,
                expectedBlackPsqt,
                actualWhite,
                actualBlack,
                actualWhitePsqt,
                actualBlackPsqt,
                scratch,
                "KAYP reused ply branch transition");
        }

        private static void AssertKaypStackMatchesRefresh(
            KaypNetwork network,
            KaypAccumulatorStack stack,
            Position position,
            short[] expectedWhite,
            short[] expectedBlack,
            long[] expectedWhitePsqt,
            long[] expectedBlackPsqt,
            short[] actualWhite,
            short[] actualBlack,
            long[] actualWhitePsqt,
            long[] actualBlackPsqt,
            int[] scratch,
            string message)
        {
            network.RefreshAccumulator(
                position,
                true,
                expectedWhite,
                0,
                expectedWhitePsqt,
                0,
                scratch,
                ProductionNnueExecutionMode.Scalar);
            network.RefreshAccumulator(
                position,
                false,
                expectedBlack,
                0,
                expectedBlackPsqt,
                0,
                scratch,
                ProductionNnueExecutionMode.Scalar);
            stack.CopyCurrentState(
                position, true, actualWhite, actualWhitePsqt);
            stack.CopyCurrentState(
                position, false, actualBlack, actualBlackPsqt);
            EqualArrays(expectedWhite, actualWhite, message + " white transformer");
            EqualArrays(expectedBlack, actualBlack, message + " black transformer");
            EqualArrays(expectedWhitePsqt, actualWhitePsqt, message + " white PSQT");
            EqualArrays(expectedBlackPsqt, actualBlackPsqt, message + " black PSQT");
        }

        private static int RunProductionNnueStressCommand(int uniquePositionStates)
        {
            Stopwatch timer = Stopwatch.StartNew();
            try
            {
                ProductionNnueStressResult result = RunProductionNnueRandomizedValidation(
                    uniquePositionStates);
                timer.Stop();
                Console.WriteLine(
                    "{\"validator\":\"production_halfka_oracle_v1\""
                    + ",\"seed\":\"0x" + result.Seed.ToString("X16") + "\""
                    + ",\"hidden_size\":" + result.HiddenSize
                    + ",\"feature_count\":" + HalfKAv2Hm.FeatureCount
                    + ",\"weight_hash_fnv1a64\":\"0x"
                    + result.WeightHash.ToString("X16") + "\""
                    + ",\"parameter_hash_fnv1a64\":\"0x"
                    + result.ParameterHash.ToString("X16") + "\""
                    + ",\"state_sequence_hash_fnv1a64\":\"0x"
                    + result.StateSequenceHash.ToString("X16") + "\""
                    + ",\"aggregate_accumulator_hash_fnv1a64\":\"0x"
                    + result.AggregateAccumulatorHash.ToString("X16") + "\""
                    + ",\"execution_mode\":\"" + result.ExecutionMode + "\""
                    + ",\"unique_position_states\":" + result.UniquePositionStates
                    + ",\"perspective_accumulator_comparisons\":"
                    + result.AccumulatorComparisons
                    + ",\"mismatches\":" + result.MismatchCount
                    + ",\"games\":" + result.GameCount
                    + ",\"legal_plies\":" + result.LegalPlies
                    + ",\"resets\":" + result.ResetCount
                    + ",\"pops\":" + result.PopCount
                    + ",\"branches\":" + result.BranchCount
                    + ",\"null_moves\":" + result.NullMoves
                    + ",\"quiet_moves\":" + result.QuietMoves
                    + ",\"captures\":" + result.Captures
                    + ",\"double_pushes\":" + result.DoublePushes
                    + ",\"en_passant\":" + result.EnPassantMoves
                    + ",\"castles\":" + result.Castles
                    + ",\"white_kingside_castles\":" + result.WhiteKingSideCastles
                    + ",\"white_queenside_castles\":" + result.WhiteQueenSideCastles
                    + ",\"black_kingside_castles\":" + result.BlackKingSideCastles
                    + ",\"black_queenside_castles\":" + result.BlackQueenSideCastles
                    + ",\"promotions\":" + result.Promotions
                    + ",\"quiet_promotions\":" + result.QuietPromotions
                    + ",\"capture_promotions\":" + result.CapturePromotions
                    + ",\"queen_promotions\":" + result.QueenPromotions
                    + ",\"rook_promotions\":" + result.RookPromotions
                    + ",\"bishop_promotions\":" + result.BishopPromotions
                    + ",\"knight_promotions\":" + result.KnightPromotions
                    + ",\"king_moves\":" + result.KingMoves
                    + ",\"targeted_roots\":" + result.TargetedRoots
                    + ",\"elapsed_ms\":" + timer.ElapsedMilliseconds
                    + "}");
                if (result.UniquePositionStates != uniquePositionStates
                    || result.AccumulatorComparisons != uniquePositionStates * 2L
                    || result.MismatchCount != 0L)
                {
                    return 1;
                }
                return 0;
            }
            catch (Exception error)
            {
                timer.Stop();
                Console.Error.WriteLine("Production NNUE stress failed: " + error);
                return 1;
            }
        }

        private static ProductionNnueStressResult RunProductionNnueRandomizedValidation(
            int targetUniquePositionStates)
        {
            if (targetUniquePositionStates < 32)
                throw new ArgumentOutOfRangeException("targetUniquePositionStates");

            const int hiddenSize = 17;
            ulong weightHash;
            ulong parameterHash;
            ProductionNnueNetwork network = CreateProductionNetwork(
                hiddenSize, out weightHash, out parameterHash);
            ProductionNnueAccumulatorStack stack = new ProductionNnueAccumulatorStack(
                network, 256, ProductionNnueExecutionMode.Auto);
            ProductionNnueStressResult result = new ProductionNnueStressResult
            {
                Seed = 0xC6BC279692B5CC83UL,
                HiddenSize = hiddenSize,
                WeightHash = weightHash,
                ParameterHash = parameterHash,
                ExecutionMode = ProductionNnueNetwork.ResolveExecutionMode(
                    ProductionNnueExecutionMode.Auto).ToString(),
                StateSequenceHash = FnvOffsetBasis,
                AggregateAccumulatorHash = FnvOffsetBasis
            };
            ProductionNnueOracleBuffers buffers = new ProductionNnueOracleBuffers(hiddenSize);
            HashSet<ulong> uniqueKeys = new HashSet<ulong>();

            RunProductionNnueTargetedPrelude(
                network, stack, buffers, uniqueKeys, result);

            Position position = Position.FromFen(Board.StartFen);
            ResetProductionNnueOracle(stack, position, result, false);
            ulong randomState = result.Seed;
            Move[] moves = new Move[Position.MaximumMoves];
            while (result.UniquePositionStates < targetUniquePositionStates)
            {
                ValidateProductionNnueOracleState(
                    network, stack, position, buffers, uniqueKeys, result,
                    targetUniquePositionStates);
                if (result.UniquePositionStates >= targetUniquePositionStates)
                    break;

                int count = position.GenerateLegalMoves(moves);
                if (count == 0 || position.HalfmoveClock >= 120
                    || stack.CurrentPly >= 240)
                {
                    position = Position.FromFen(Board.StartFen);
                    ResetProductionNnueOracle(stack, position, result, false);
                    continue;
                }

                Move move = moves[(int)(NextRandom(ref randomState) % (ulong)count)];
                RecordProductionNnueMove(result, position, move);
                UndoState undo = position.MakeMove(move);
                stack.PushMove(position, undo);
                ++result.LegalPlies;
            }
            return result;
        }

        private static void RunProductionNnueTargetedPrelude(
            ProductionNnueNetwork network,
            ProductionNnueAccumulatorStack stack,
            ProductionNnueOracleBuffers buffers,
            HashSet<ulong> uniqueKeys,
            ProductionNnueStressResult result)
        {
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                Board.StartFen, "e2e4");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                Board.StartFen, "g1f3");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k3/8/8/8/8/8/3p4/4K3 w - - 0 1", "e1d2");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1", "e5d6");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1", "a7a8q");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1", "a7a8r");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1", "a7a8b");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k3/P7/8/8/8/8/8/4K3 w - - 0 1", "a7a8n");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "4k2r/6P1/8/8/8/8/8/4K3 w - - 0 1", "g7h8q");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1g1");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1c1");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1", "e8g8");
            RunProductionNnueTargetedMove(
                network, stack, buffers, uniqueKeys, result,
                "r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1", "e8c8");

            Position nullPosition = Position.FromFen(
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
            ResetProductionNnueOracle(stack, nullPosition, result, true);
            ValidateProductionNnueOracleState(
                network, stack, nullPosition, buffers, uniqueKeys, result, int.MaxValue);
            NullUndoState nullUndo = nullPosition.MakeNullMove();
            stack.PushNull(nullPosition, nullUndo);
            ++result.NullMoves;
            ValidateProductionNnueOracleState(
                network, stack, nullPosition, buffers, uniqueKeys, result, int.MaxValue);
            stack.Pop();
            nullPosition.UnmakeNullMove(nullUndo);
            ++result.PopCount;

            Position branchPosition = Position.FromFen(Board.StartFen);
            ResetProductionNnueOracle(stack, branchPosition, result, true);
            Move firstMove = ParseMove(branchPosition, "e2e4");
            RecordProductionNnueMove(result, branchPosition, firstMove);
            UndoState firstUndo = branchPosition.MakeMove(firstMove);
            stack.PushMove(branchPosition, firstUndo);
            ++result.LegalPlies;
            ValidateProductionNnueOracleState(
                network, stack, branchPosition, buffers, uniqueKeys, result, int.MaxValue);
            stack.Pop();
            branchPosition.UnmakeMove(firstUndo);
            ++result.PopCount;
            Move branchMove = ParseMove(branchPosition, "d2d4");
            RecordProductionNnueMove(result, branchPosition, branchMove);
            UndoState branchUndo = branchPosition.MakeMove(branchMove);
            stack.PushMove(branchPosition, branchUndo);
            ++result.LegalPlies;
            ++result.BranchCount;
            ValidateProductionNnueOracleState(
                network, stack, branchPosition, buffers, uniqueKeys, result, int.MaxValue);
        }

        private static void RunProductionNnueTargetedMove(
            ProductionNnueNetwork network,
            ProductionNnueAccumulatorStack stack,
            ProductionNnueOracleBuffers buffers,
            HashSet<ulong> uniqueKeys,
            ProductionNnueStressResult result,
            string fen,
            string uci)
        {
            Position position = Position.FromFen(fen);
            ResetProductionNnueOracle(stack, position, result, true);
            ValidateProductionNnueOracleState(
                network, stack, position, buffers, uniqueKeys, result, int.MaxValue);
            Move move = ParseMove(position, uci);
            RecordProductionNnueMove(result, position, move);
            UndoState undo = position.MakeMove(move);
            stack.PushMove(position, undo);
            ++result.LegalPlies;
            ValidateProductionNnueOracleState(
                network, stack, position, buffers, uniqueKeys, result, int.MaxValue);
        }

        private static void ResetProductionNnueOracle(
            ProductionNnueAccumulatorStack stack,
            Position position,
            ProductionNnueStressResult result,
            bool targeted)
        {
            stack.Reset(position);
            ++result.GameCount;
            ++result.ResetCount;
            if (targeted)
                ++result.TargetedRoots;
        }

        private static void ValidateProductionNnueOracleState(
            ProductionNnueNetwork network,
            ProductionNnueAccumulatorStack stack,
            Position position,
            ProductionNnueOracleBuffers buffers,
            HashSet<ulong> uniqueKeys,
            ProductionNnueStressResult result,
            int maximumUniqueStates)
        {
            if (result.UniquePositionStates >= maximumUniqueStates
                || !uniqueKeys.Add(position.Key))
            {
                return;
            }

            network.RefreshAccumulator(
                position, true, buffers.ExpectedWhite, 0, buffers.FeatureScratch,
                ProductionNnueExecutionMode.Scalar);
            network.RefreshAccumulator(
                position, false, buffers.ExpectedBlack, 0, buffers.FeatureScratch,
                ProductionNnueExecutionMode.Scalar);
            stack.CopyCurrentAccumulator(position, true, buffers.ActualWhite);
            stack.CopyCurrentAccumulator(position, false, buffers.ActualBlack);

            if (!ShortArraysEqual(buffers.ExpectedWhite, buffers.ActualWhite))
                ++result.MismatchCount;
            if (!ShortArraysEqual(buffers.ExpectedBlack, buffers.ActualBlack))
                ++result.MismatchCount;
            result.AccumulatorComparisons += 2L;
            ++result.UniquePositionStates;
            result.StateSequenceHash = HashUInt64Fnv1a(
                result.StateSequenceHash, position.Key);
            result.AggregateAccumulatorHash = HashShortArrayFnv1a(
                result.AggregateAccumulatorHash, buffers.ActualWhite);
            result.AggregateAccumulatorHash = HashShortArrayFnv1a(
                result.AggregateAccumulatorHash, buffers.ActualBlack);
        }

        private static void RecordProductionNnueMove(
            ProductionNnueStressResult result,
            Position position,
            Move move)
        {
            Piece movingPiece = position.PieceAt(move.From);
            if (move.IsCapture)
                ++result.Captures;
            else
                ++result.QuietMoves;
            if ((move.Flags & MoveFlags.DoublePush) != 0)
                ++result.DoublePushes;
            if ((move.Flags & MoveFlags.EnPassant) != 0)
                ++result.EnPassantMoves;
            if ((move.Flags & MoveFlags.Castle) != 0)
            {
                ++result.Castles;
                if (move.To == 6) ++result.WhiteKingSideCastles;
                else if (move.To == 2) ++result.WhiteQueenSideCastles;
                else if (move.To == 62) ++result.BlackKingSideCastles;
                else if (move.To == 58) ++result.BlackQueenSideCastles;
            }
            if ((move.Flags & MoveFlags.Promotion) != 0)
            {
                ++result.Promotions;
                if (move.IsCapture) ++result.CapturePromotions;
                else ++result.QuietPromotions;
                if (move.PromotionType == 1) ++result.KnightPromotions;
                else if (move.PromotionType == 2) ++result.BishopPromotions;
                else if (move.PromotionType == 3) ++result.RookPromotions;
                else ++result.QueenPromotions;
            }
            if (Pieces.TypeOf(movingPiece) == 5)
                ++result.KingMoves;
        }

        private const ulong FnvOffsetBasis = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        private static ulong HashUInt64Fnv1a(ulong hash, ulong value)
        {
            for (int shift = 0; shift < 64; shift += 8)
            {
                hash ^= (byte)(value >> shift);
                hash = unchecked(hash * FnvPrime);
            }
            return hash;
        }

        private static ulong HashShortArrayFnv1a(ulong hash, short[] values)
        {
            for (int index = 0; index < values.Length; ++index)
            {
                ushort value = unchecked((ushort)values[index]);
                hash ^= (byte)value;
                hash = unchecked(hash * FnvPrime);
                hash ^= (byte)(value >> 8);
                hash = unchecked(hash * FnvPrime);
            }
            return hash;
        }

        private static bool ShortArraysEqual(short[] first, short[] second)
        {
            if (first.Length != second.Length)
                return false;
            for (int index = 0; index < first.Length; ++index)
            {
                if (first[index] != second[index])
                    return false;
            }
            return true;
        }

        private sealed class ProductionNnueOracleBuffers
        {
            internal ProductionNnueOracleBuffers(int hiddenSize)
            {
                FeatureScratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
                ExpectedWhite = new short[hiddenSize];
                ExpectedBlack = new short[hiddenSize];
                ActualWhite = new short[hiddenSize];
                ActualBlack = new short[hiddenSize];
            }

            internal readonly int[] FeatureScratch;
            internal readonly short[] ExpectedWhite;
            internal readonly short[] ExpectedBlack;
            internal readonly short[] ActualWhite;
            internal readonly short[] ActualBlack;
        }

        private sealed class ProductionNnueStressResult
        {
            internal ulong Seed;
            internal int HiddenSize;
            internal ulong WeightHash;
            internal ulong ParameterHash;
            internal string ExecutionMode;
            internal int UniquePositionStates;
            internal long AccumulatorComparisons;
            internal long MismatchCount;
            internal int GameCount;
            internal int LegalPlies;
            internal int ResetCount;
            internal int PopCount;
            internal int BranchCount;
            internal int NullMoves;
            internal int QuietMoves;
            internal int Captures;
            internal int DoublePushes;
            internal int EnPassantMoves;
            internal int Castles;
            internal int WhiteKingSideCastles;
            internal int WhiteQueenSideCastles;
            internal int BlackKingSideCastles;
            internal int BlackQueenSideCastles;
            internal int Promotions;
            internal int QuietPromotions;
            internal int CapturePromotions;
            internal int QueenPromotions;
            internal int RookPromotions;
            internal int BishopPromotions;
            internal int KnightPromotions;
            internal int KingMoves;
            internal int TargetedRoots;
            internal ulong StateSequenceHash;
            internal ulong AggregateAccumulatorHash;
        }

        private static ProductionNnueNetwork CreateProductionNetwork(int hiddenSize)
        {
            ulong ignoredWeightHash;
            ulong ignoredParameterHash;
            return CreateProductionNetwork(
                hiddenSize, out ignoredWeightHash, out ignoredParameterHash);
        }

        private static ProductionNnueNetwork CreateProductionNetwork(
            int hiddenSize,
            out ulong weightHash,
            out ulong parameterHash)
        {
            short[] biases = new short[hiddenSize];
            short[] weights = new short[checked(HalfKAv2Hm.FeatureCount * hiddenSize)];
            for (int neuron = 0; neuron < hiddenSize; ++neuron)
                biases[neuron] = (short)((neuron * 29) % 401 - 200);
            for (int feature = 0; feature < HalfKAv2Hm.FeatureCount; ++feature)
            {
                int offset = feature * hiddenSize;
                for (int neuron = 0; neuron < hiddenSize; ++neuron)
                {
                    weights[offset + neuron] = (short)(
                        ((feature * 131L + neuron * 37L + feature / 7) % 511) - 255);
                }
            }
            weightHash = HashShortArrayFnv1a(FnvOffsetBasis, weights);
            parameterHash = HashShortArrayFnv1a(
                HashShortArrayFnv1a(FnvOffsetBasis, biases), weights);
            return ProductionNnueNetwork.CreateForValidation(biases, weights);
        }

        private static byte[] BuildKaypSyntheticFixture()
        {
            byte[] data = new byte[KaypNetwork.FileBytes];
            data[0] = (byte)'K';
            data[1] = (byte)'A';
            data[2] = (byte)'Y';
            data[3] = (byte)'P';
            WriteUInt16(data, 4, 1);
            WriteUInt16(data, 6, 256);
            WriteUInt32(data, 8, 0x01020304U);
            WriteUInt32(data, 12, 1U);
            WriteUInt32(data, 16, 0U);
            WriteUInt32(data, 20, 6490400U);
            WriteUInt32(data, 24, 22528U);
            WriteUInt16(data, 28, 128);
            WriteUInt16(data, 30, 64);
            data[32] = 2;
            data[33] = 8;
            data[34] = 8;
            data[35] = 32;
            data[36] = 11;
            data[37] = 32;
            WriteUInt16(data, 38, 704);
            WriteUInt16(data, 40, 128);
            data[42] = 16;
            data[43] = 16;
            data[44] = 32;
            data[45] = 16;
            WriteUInt16(data, 46, 255);
            data[48] = 8;
            data[49] = 1;
            WriteUInt16(data, 50, 255);
            WriteUInt16(data, 52, 64);
            WriteUInt16(data, 54, 16320);
            WriteUInt16(data, 56, 16320);
            WriteUInt16(data, 58, 20000);
            data[60] = 1;
            data[61] = 1;
            WriteUInt16(data, 62, 0);
            Buffer.BlockCopy(
                KaypNetwork.CopyCompiledFeatureSchemaSha256(), 0, data, 64, 32);
            WriteSha256Ascii(data, 96, "KAYP v1 synthetic campaign");
            WriteSha256Ascii(data, 128, "KAYP v1 synthetic KAYD manifest");
            WriteSha256Ascii(data, 160, "KAYP v1 synthetic training config");
            WriteSha256Ascii(data, 192, "KAYP v1 synthetic checkpoint");
            WriteSha256Ascii(data, 224, "KAYP v1 synthetic exporter");

            WriteInt16(data, KaypNetwork.TransformerBiasOffset + 1 * 2, 32760);
            WriteInt16(data, KaypNetwork.TransformerBiasOffset + 65 * 2, 32760);
            WriteKaypTransformerWeight(data, 21832, 0, 256);
            WriteKaypTransformerWeight(data, 21832, 64, 256);
            WriteKaypTransformerWeight(data, 21936, 0, 128);
            WriteKaypTransformerWeight(data, 21936, 64, 128);
            WriteKaypTransformerWeight(data, 22468, 1, 100);
            WriteKaypTransformerWeight(data, 22468, 65, 100);
            WriteKaypTransformerWeight(data, 22524, 1, 100);
            WriteKaypTransformerWeight(data, 22524, 65, 100);
            WriteInt32(
                data,
                KaypNetwork.PsqtWeightOffset + (21832 * 8) * 4,
                16320);
            WriteInt16(data, KaypNetwork.HeadWeightOffset, 64);
            WriteInt16(
                data,
                KaypNetwork.HeadWeightOffset + 64 * 2,
                -32);
            RewriteKaypChecksum(data);
            return data;
        }

        private static void AssertKaypSyntheticOracle(
            KaypNetwork network,
            string fen,
            long rawHead,
            long rawPsqt,
            long rawScore,
            int centipawns)
        {
            Position position = Position.FromFen(fen);
            short[] white = new short[KaypNetwork.HiddenSize];
            short[] black = new short[KaypNetwork.HiddenSize];
            long[] whitePsqt = new long[KaypNetwork.PsqtBucketCount];
            long[] blackPsqt = new long[KaypNetwork.PsqtBucketCount];
            int[] scratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
            network.RefreshAccumulator(
                position,
                true,
                white,
                0,
                whitePsqt,
                0,
                scratch,
                ProductionNnueExecutionMode.Scalar);
            network.RefreshAccumulator(
                position,
                false,
                black,
                0,
                blackPsqt,
                0,
                scratch,
                ProductionNnueExecutionMode.Scalar);
            byte[] inputs = new byte[KaypNetwork.HeadInputCount];
            short[] widened = new short[KaypNetwork.HeadInputCount];
            KaypEvaluationResult result = network.EvaluateAccumulatorsDetailed(
                position,
                white,
                0,
                black,
                0,
                whitePsqt,
                0,
                blackPsqt,
                0,
                ProductionNnueExecutionMode.Scalar,
                inputs,
                widened);
            Equal(rawHead, result.RawHead, "KAYP synthetic raw head " + fen);
            Equal(rawPsqt, result.RawPsqt, "KAYP synthetic raw PSQT " + fen);
            Equal(rawScore, result.RawScore, "KAYP synthetic raw score " + fen);
            Equal(centipawns, result.Centipawns, "KAYP synthetic centipawns " + fen);
        }

        private static void AssertKaypSyntheticProvenanceAudit(KaypNetwork network)
        {
            string directory = Path.Combine(
                Path.GetTempPath(), "kayp-provenance-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string campaign = Path.Combine(directory, "campaign.bin");
            string manifest = Path.Combine(directory, "manifest.bin");
            string training = Path.Combine(directory, "training.bin");
            string checkpoint = Path.Combine(directory, "checkpoint.bin");
            string exporter = Path.Combine(directory, "exporter.bin");
            try
            {
                File.WriteAllText(campaign, "KAYP v1 synthetic campaign", Encoding.ASCII);
                File.WriteAllText(
                    manifest, "KAYP v1 synthetic KAYD manifest", Encoding.ASCII);
                File.WriteAllText(
                    training, "KAYP v1 synthetic training config", Encoding.ASCII);
                File.WriteAllText(
                    checkpoint, "KAYP v1 synthetic checkpoint", Encoding.ASCII);
                File.WriteAllText(exporter, "KAYP v1 synthetic exporter", Encoding.ASCII);
                network.ReauthenticateProvenance(
                    campaign, manifest, training, checkpoint, exporter);
                File.AppendAllText(exporter, "corrupt", Encoding.ASCII);
                ThrowsInvalidData(delegate
                {
                    network.ReauthenticateProvenance(
                        campaign, manifest, training, checkpoint, exporter);
                });
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        }

        private static void FillKaypHeadCase(
            int sample,
            ref ulong random,
            short[] white,
            short[] black,
            long[] whitePsqt,
            long[] blackPsqt,
            int[] biases,
            short[] weights,
            out int pieceCount,
            out bool whiteToMove)
        {
            short[] boundaries = { -32768, -1, 0, 1, 254, 255, 256, 32767 };
            for (int lane = 0; lane < KaypNetwork.HiddenSize; ++lane)
            {
                white[lane] = lane < boundaries.Length
                    ? boundaries[(sample + lane) % boundaries.Length]
                    : unchecked((short)((NextRandom(ref random) & 0xffffUL) - 32768L));
            }
            for (int lane = 0; lane < KaypNetwork.HiddenSize; ++lane)
            {
                black[lane] = lane < boundaries.Length
                    ? boundaries[(sample + 3 + lane) % boundaries.Length]
                    : unchecked((short)((NextRandom(ref random) & 0xffffUL) - 32768L));
            }
            pieceCount = 2 + (int)(NextRandom(ref random) % 31UL);
            int bucket = KaypNetwork.MaterialBucket(pieceCount);
            whiteToMove = (NextRandom(ref random) & 1UL) != 0;
            for (int index = 0; index < KaypNetwork.PsqtBucketCount; ++index)
            {
                whitePsqt[index] = (long)(NextRandom(ref random) & 0x1ffffffffUL)
                    - 0x100000000L;
            }
            for (int index = 0; index < KaypNetwork.PsqtBucketCount; ++index)
            {
                blackPsqt[index] = (long)(NextRandom(ref random) & 0x1ffffffffUL)
                    - 0x100000000L;
            }
            if (sample == 0)
            {
                whitePsqt[bucket] = 500000000L;
                blackPsqt[bucket] = 0L;
                whiteToMove = true;
            }
            else if (sample == 1)
            {
                whitePsqt[bucket] = 0L;
                blackPsqt[bucket] = 500000000L;
                whiteToMove = true;
            }
            Array.Clear(biases, 0, biases.Length);
            biases[bucket] = unchecked((int)(
                (NextRandom(ref random) & 0xffffffffUL) - 0x80000000UL));
            Array.Clear(weights, 0, weights.Length);
            for (int lane = 0; lane < KaypNetwork.HeadInputCount; ++lane)
            {
                weights[bucket * KaypNetwork.HeadInputCount + lane] =
                    lane < boundaries.Length
                        ? boundaries[(sample + 7 + lane) % boundaries.Length]
                        : unchecked((short)(
                            (NextRandom(ref random) & 0xffffUL) - 32768L));
            }
        }

        private static void WriteKaypTransformerWeight(
            byte[] data,
            int feature,
            int neuron,
            short value)
        {
            WriteInt16(
                data,
                KaypNetwork.TransformerWeightOffset
                    + (feature * KaypNetwork.HiddenSize + neuron) * 2,
                value);
        }

        private static void WriteSha256Ascii(
            byte[] data,
            int offset,
            string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.ASCII.GetBytes(value));
                Buffer.BlockCopy(digest, 0, data, offset, digest.Length);
            }
        }

        private static void RewriteKaypChecksum(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(
                    data, 0, KaypNetwork.ChecksumOffset);
                Buffer.BlockCopy(
                    digest,
                    0,
                    data,
                    KaypNetwork.ChecksumOffset,
                    digest.Length);
            }
        }

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
                return BytesToHex(sha.ComputeHash(data));
        }

        private static string BytesToHex(byte[] data)
        {
            StringBuilder text = new StringBuilder(data.Length * 2);
            for (int index = 0; index < data.Length; ++index)
                text.Append(data[index].ToString("x2"));
            return text.ToString();
        }

        private static void WriteUInt16(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
        }

        private static void WriteInt16(byte[] data, int offset, int value)
        {
            WriteUInt16(data, offset, unchecked((ushort)value));
        }

        private static void WriteInt32(byte[] data, int offset, int value)
        {
            WriteUInt32(data, offset, unchecked((uint)value));
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            stream.WriteByte((byte)value);
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 24));
        }

        private static void WriteInt32(Stream stream, int value)
        {
            WriteUInt32(stream, unchecked((uint)value));
        }

        private static void WriteInt64(Stream stream, long value)
        {
            ulong bits = unchecked((ulong)value);
            for (int shift = 0; shift < 64; shift += 8)
                stream.WriteByte((byte)(bits >> shift));
        }

        private sealed class ChunkedReadStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _maximumRead;
            private int _position;

            internal ChunkedReadStream(byte[] data, int maximumRead)
            {
                _data = data;
                _maximumRead = maximumRead;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position
            {
                get { return _position; }
                set { throw new NotSupportedException(); }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_position == _data.Length)
                    return 0;
                int amount = Math.Min(
                    Math.Min(count, _maximumRead), _data.Length - _position);
                Buffer.BlockCopy(_data, _position, buffer, offset, amount);
                _position += amount;
                return amount;
            }

            public override int ReadByte()
            {
                return _position < _data.Length ? _data[_position++] : -1;
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }
            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }
            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }

        private static ProductionNnueNetwork CreateSparseOverflowProductionNetwork(
            int hiddenSize,
            Position[] positions)
        {
            short[] biases = new short[hiddenSize];
            for (int neuron = 0; neuron < hiddenSize; ++neuron)
            {
                biases[neuron] = neuron == 0
                    ? (short)30000
                    : unchecked((short)(28000 + neuron * 911));
            }
            short[] weights = new short[checked(HalfKAv2Hm.FeatureCount * hiddenSize)];
            bool[] populated = new bool[HalfKAv2Hm.FeatureCount];
            int[] features = new int[HalfKAv2Hm.MaximumActiveFeatures];
            for (int sample = 0; sample < positions.Length; ++sample)
            {
                for (int side = 0; side < 2; ++side)
                {
                    int count = HalfKAv2Hm.EnumerateActiveFeatures(
                        positions[sample], side == 0, features);
                    for (int index = 0; index < count; ++index)
                    {
                        int feature = features[index];
                        if (populated[feature])
                            continue;
                        populated[feature] = true;
                        int offset = feature * hiddenSize;
                        for (int neuron = 0; neuron < hiddenSize; ++neuron)
                        {
                            weights[offset + neuron] = neuron == 0
                                ? (short)30000
                                : unchecked((short)(
                                    feature * 313 + neuron * 1709 + 12345));
                        }
                    }
                }
            }
            return ProductionNnueNetwork.CreateForValidation(biases, weights);
        }

        private static short[] CreateProductionAccumulatorSeed(int hiddenSize)
        {
            short[] values = new short[hiddenSize];
            for (int neuron = 0; neuron < hiddenSize; ++neuron)
                values[neuron] = unchecked((short)(31000 + neuron * 997));
            return values;
        }

        private static void AssertProductionMoveMatchesRefresh(
            ProductionNnueNetwork network,
            string fen,
            string uci,
            string message)
        {
            Position position = Position.FromFen(fen);
            ProductionNnueAccumulatorStack stack = new ProductionNnueAccumulatorStack(
                network, 4, ProductionNnueExecutionMode.Auto);
            stack.Reset(position);
            Move move = ParseMove(position, uci);
            UndoState undo = position.MakeMove(move);
            stack.PushMove(position, undo);
            AssertProductionStackMatchesRefresh(network, stack, position, message);
            stack.Pop();
            position.UnmakeMove(undo);
            AssertProductionStackMatchesRefresh(
                network, stack, position, message + " after pop");
        }

        private static void AssertProductionStackMatchesRefresh(
            ProductionNnueNetwork network,
            ProductionNnueAccumulatorStack stack,
            Position position,
            string message)
        {
            int[] scratch = new int[HalfKAv2Hm.MaximumActiveFeatures];
            short[] expectedWhite = new short[network.HiddenSize];
            short[] expectedBlack = new short[network.HiddenSize];
            short[] actualWhite = new short[network.HiddenSize];
            short[] actualBlack = new short[network.HiddenSize];
            network.RefreshAccumulator(
                position, true, expectedWhite, 0, scratch,
                ProductionNnueExecutionMode.Scalar);
            network.RefreshAccumulator(
                position, false, expectedBlack, 0, scratch,
                ProductionNnueExecutionMode.Scalar);
            stack.CopyCurrentAccumulator(position, true, actualWhite);
            stack.CopyCurrentAccumulator(position, false, actualBlack);
            EqualArrays(expectedWhite, actualWhite, message + " white");
            EqualArrays(expectedBlack, actualBlack, message + " black");
        }

        private static Move ParseMove(Position position, string uci)
        {
            Move move;
            True(position.TryParseUciMove(uci, out move),
                "expected legal move " + uci + " in " + position.ToFen());
            return move;
        }

        private static int CountKingChannelFeatures(int[] features)
        {
            int count = 0;
            for (int index = 0; index < features.Length; ++index)
            {
                int withinBucket = features[index] % HalfKAv2Hm.PieceSquaresPerBucket;
                if (withinBucket / 64 == 10)
                    ++count;
            }
            return count;
        }

        private static void EqualIntSets(int[] expected, int[] actual, string message)
        {
            Equal(expected.Length, actual.Length, message + " length");
            HashSet<int> values = new HashSet<int>(expected);
            for (int index = 0; index < actual.Length; ++index)
            {
                if (!values.Remove(actual[index]))
                    throw new InvalidOperationException(
                        message + ": unexpected value " + actual[index]);
            }
            Equal(0, values.Count, message + " missing values");
        }

        private static void FindsForcedMate()
        {
            Position position = Position.FromFen("7k/5Q2/6K1/8/8/8/8/8 w - - 0 1");
            SearchResult result = Search(position, 4);
            False(result.BestMove.IsNone, "mate search returned no move");
            UndoState undo = position.MakeMove(result.BestMove);
            Move[] replies = new Move[Position.MaximumMoves];
            int replyCount = position.GenerateLegalMoves(replies);
            bool checkmate = replyCount == 0 && position.IsInCheck(position.WhiteToMove);
            position.UnmakeMove(undo);
            True(checkmate, "search did not choose mate in one; chose " + result.BestMove.ToUci());
            True(result.Score >= Searcher.MateScore - 2, "mate score not reported");
        }

        private static void Rule50MateOutranksDraw()
        {
            const string mateFen = "7k/5Q2/5K2/8/8/8/8/8 w - - 99 1";
            for (int depth = 1; depth <= 4; ++depth)
            {
                SearchResult result = Search(Position.FromFen(mateFen), depth);
                Equal("f7g7", result.BestMove.ToUci(),
                    "Qg7 checkmate at rule 50 depth " + depth);
                Equal(Searcher.MateScore - 1, result.Score,
                    "Qg7 checkmate score at rule 50 depth " + depth);
            }

            Position checkedDraw = Position.FromFen(
                "7k/8/8/8/8/8/7R/K7 b - - 100 1");
            True(checkedDraw.IsInCheck(checkedDraw.WhiteToMove),
                "rule 50 escape position must start in check");
            Move[] escapes = new Move[Position.MaximumMoves];
            True(checkedDraw.GenerateLegalMoves(escapes) > 0,
                "rule 50 escape position must have a legal move");
            SearchResult drawResult = Search(checkedDraw, 4);
            Equal(0, drawResult.Score,
                "checked position with a legal escape at clock 100 remains a draw");
            Move parsed;
            True(checkedDraw.TryParseUciMove(drawResult.BestMove.ToUci(), out parsed),
                "checked rule 50 draw returned an illegal escape");

            Searcher boundarySearcher = new Searcher(1);
            Equal(0, boundarySearcher.DrawOrMateScoreForValidation(checkedDraw, 127),
                "checked rule 50 draw is safe at maximum searchable ply");
            Position checkmateAtBoundary = Position.FromFen(
                "7k/6Q1/6K1/8/8/8/8/8 b - - 100 1");
            Equal(-Searcher.MateScore + 127,
                boundarySearcher.DrawOrMateScoreForValidation(checkmateAtBoundary, 127),
                "rule 50 checkmate is safe at maximum searchable ply");
        }

        private static void MaximumPlyPreservesMateAndStalemate()
        {
            Searcher searcher = new Searcher(1);
            Position checkmate = Position.FromFen(
                "7k/6Q1/6K1/8/8/8/8/8 b - - 0 1");
            Equal(-Searcher.MateScore + Searcher.MaximumPly - 1,
                searcher.MaximumPlyScoreForValidation(checkmate),
                "checkmate at maximum ply");

            Position stalemate = Position.FromFen(
                "7k/5Q2/6K1/8/8/8/8/8 b - - 0 1");
            False(stalemate.IsInCheck(stalemate.WhiteToMove),
                "maximum-ply stalemate must not start in check");
            Move[] moves = new Move[Position.MaximumMoves];
            Equal(0, stalemate.GenerateLegalMoves(moves),
                "maximum-ply stalemate must have no legal move");
            Equal(0, searcher.MaximumPlyScoreForValidation(stalemate),
                "stalemate at maximum ply");
        }

        private static void Rule50TranspositionTableIsIsolated()
        {
            const string clock0Fen = "7k/8/8/8/8/8/5Q2/6K1 w - - 0 1";
            const string clock98Fen = "7k/8/8/8/8/8/5Q2/6K1 w - - 98 1";
            const int depth = 4;

            SearchResult cold0 = Search(Position.FromFen(clock0Fen), depth);
            SearchResult cold98 = Search(Position.FromFen(clock98Fen), depth);
            True(cold0.Score > 0, "clock 0 KQK must retain a winning score");
            Equal(0, cold98.Score, "clock 98 KQK must reach the rule 50 draw");

            Searcher forward = new Searcher(8);
            Search(forward, Position.FromFen(clock0Fen), depth);
            SearchResult warm98 = Search(forward, Position.FromFen(clock98Fen), depth);
            Equal(cold98.Score, warm98.Score,
                "clock 0 warm hash must not contaminate clock 98");

            Searcher reverse = new Searcher(8);
            Search(reverse, Position.FromFen(clock98Fen), depth);
            SearchResult warm0 = Search(reverse, Position.FromFen(clock0Fen), depth);
            Equal(cold0.Score, warm0.Score,
                "clock 98 warm hash must not contaminate clock 0");
        }

        private static void StaticExchangeScoresTactics()
        {
            Position freeQueen = Position.FromFen("4k3/8/8/4q3/3P4/8/8/4K3 w - - 0 1");
            Move queenCapture;
            True(freeQueen.TryParseUciMove("d4e5", out queenCapture), "free queen capture must be legal");
            Equal(950, StaticExchange.Evaluate(freeQueen, queenCapture), "free queen SEE");

            Position poisonedPawn = Position.FromFen("r3k3/p7/8/8/8/8/8/R3K3 w - - 0 1");
            Move rookCapture;
            True(poisonedPawn.TryParseUciMove("a1a7", out rookCapture), "poisoned pawn capture must be legal");
            Equal(-400, StaticExchange.Evaluate(poisonedPawn, rookCapture), "poisoned pawn SEE");

            Position promotion = Position.FromFen("4k3/P7/8/8/8/8/8/4K3 w - - 0 1");
            Move promote;
            True(promotion.TryParseUciMove("a7a8q", out promote), "quiet promotion must be legal");
            Equal(850, StaticExchange.Evaluate(promotion, promote), "quiet promotion SEE");

            Position enPassant = Position.FromFen("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1");
            Move epCapture;
            True(enPassant.TryParseUciMove("e5d6", out epCapture), "en-passant capture must be legal");
            Equal(100, StaticExchange.Evaluate(enPassant, epCapture), "en-passant SEE");

            Position pinnedDefender = Position.FromFen("4k3/8/2n5/1B6/3p4/2Q5/8/4K3 w - - 0 1");
            Move pinnedCapture;
            True(pinnedDefender.TryParseUciMove("c3d4", out pinnedCapture), "pinned-defender capture must be legal");
            Equal(100, StaticExchange.Evaluate(pinnedDefender, pinnedCapture), "pinned defender must not recapture in SEE");
        }

        private static void LesserPieceThreatMapsTrackDanger()
        {
            Position position = Position.FromFen(
                "4k3/8/8/5n2/3R4/8/3Q4/4K3 w - - 0 1");
            Threats.LesserPieceThreats threats =
                Threats.BuildLesserPieceThreats(position, true);
            True((threats.ForPieceType(3) & Board.Bit(Board.ParseSquare("d4"))) != 0UL,
                "enemy knight should threaten the rook as a lesser piece");
            True((threats.ForPieceType(4) & Board.Bit(Board.ParseSquare("d4"))) != 0UL,
                "queen lesser-piece map should include knight attacks");
            Equal(0UL, threats.ForPieceType(1),
                "knights should only treat enemy pawns as lesser threats here");

            Position pawnDanger = Position.FromFen(
                "4k3/8/8/4p3/3B4/8/8/4K3 w - - 0 1");
            Threats.LesserPieceThreats pawnThreats =
                Threats.BuildLesserPieceThreats(pawnDanger, true);
            True((pawnThreats.ForPieceType(2) & Board.Bit(Board.ParseSquare("d4"))) != 0UL,
                "enemy pawn should threaten a bishop as a lesser piece");
        }

        private static void WinsHangingQueen()
        {
            Position position = Position.FromFen("4k3/8/8/8/8/8/4q3/4R1K1 w - - 0 1");
            SearchResult result = Search(position, 3);
            Equal("e1e2", result.BestMove.ToUci(), "hanging queen tactic");
        }

        private static void AvoidsPoisonedCapture()
        {
            Position position = Position.FromFen("r3k3/p7/8/8/8/8/8/R3K3 w - - 0 1");
            SearchResult result = Search(position, 3);
            False(result.BestMove.ToUci() == "a1a7", "search selected a SEE-losing rook capture");
        }

        private static void SharedHashSearchersRunConcurrently()
        {
            const string fen = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";
            Searcher primary = new Searcher(16);
            Searcher helper = new Searcher(primary);
            byte generation = primary.BeginSharedSearch();
            SearchLimits limits = new SearchLimits
            {
                Depth = 6,
                Infinite = true,
                SoftTimeMilliseconds = long.MaxValue,
                HardTimeMilliseconds = long.MaxValue
            };
            SearchResult helperResult = null;
            Exception helperError = null;
            Thread helperThread = new Thread(delegate()
            {
                try
                {
                    Position position = Position.FromFen(fen);
                    helperResult = helper.SearchShared(
                        position,
                        new List<ulong> { position.Key },
                        limits,
                        null,
                        7,
                        generation);
                }
                catch (Exception error)
                {
                    helperError = error;
                }
            });
            helperThread.Start();

            Position primaryPosition = Position.FromFen(fen);
            SearchResult primaryResult = primary.SearchShared(
                primaryPosition,
                new List<ulong> { primaryPosition.Key },
                limits,
                null,
                0,
                generation);
            True(helperThread.Join(10000), "shared-hash helper did not terminate");
            if (helperError != null)
                throw new Exception("shared-hash helper failed", helperError);
            Equal(6, primaryResult.Depth, "shared-hash primary depth");
            Equal(6, helperResult.Depth, "shared-hash helper depth");

            Move parsed;
            True(primaryPosition.TryParseUciMove(primaryResult.BestMove.ToUci(), out parsed),
                "shared-hash primary returned an illegal move");
            True(primaryPosition.TryParseUciMove(helperResult.BestMove.ToUci(), out parsed),
                "shared-hash helper returned an illegal move");
            Equal(primaryResult.Score, helperResult.Score, "shared-hash worker score agreement");
        }

        private static void SharedHashSearchersIsolateRule50State()
        {
            const string clock0Fen = "7k/8/8/8/8/8/5Q2/6K1 w - - 0 1";
            const string clock98Fen = "7k/8/8/8/8/8/5Q2/6K1 w - - 98 1";
            const int depth = 4;
            SearchResult cold0 = Search(Position.FromFen(clock0Fen), depth);
            SearchResult cold98 = Search(Position.FromFen(clock98Fen), depth);

            Searcher forwardOwner = new Searcher(8);
            Searcher forwardWorker = new Searcher(forwardOwner);
            Search(forwardOwner, Position.FromFen(clock0Fen), depth);
            SearchResult shared98 = Search(
                forwardWorker, Position.FromFen(clock98Fen), depth);
            Equal(cold98.Score, shared98.Score,
                "shared clock 0 hash must not contaminate clock 98");

            Searcher reverseOwner = new Searcher(8);
            Searcher reverseWorker = new Searcher(reverseOwner);
            Search(reverseOwner, Position.FromFen(clock98Fen), depth);
            SearchResult shared0 = Search(
                reverseWorker, Position.FromFen(clock0Fen), depth);
            Equal(cold0.Score, shared0.Score,
                "shared clock 98 hash must not contaminate clock 0");
        }

        private static void PreCancelledSearchStopsPromptly()
        {
            Position position = Position.FromFen(Board.StartFen);
            Searcher searcher = new Searcher(8);
            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                SearchLimits limits = new SearchLimits
                {
                    Depth = Searcher.MaximumPly - 1,
                    Infinite = true,
                    SoftTimeMilliseconds = long.MaxValue,
                    HardTimeMilliseconds = long.MaxValue,
                    CancellationToken = cancellation.Token
                };
                Stopwatch timer = Stopwatch.StartNew();
                SearchResult result = searcher.Search(
                    position,
                    new List<ulong> { position.Key },
                    limits,
                    null);
                timer.Stop();
                True(timer.ElapsedMilliseconds < 1000, "pre-cancelled search did not stop promptly");
                Move parsed;
                True(position.TryParseUciMove(result.BestMove.ToUci(), out parsed),
                    "pre-cancelled search returned an illegal fallback move");
            }
        }

        private static void FixedMoveTimeRetainsSearchBudget()
        {
            using (UciEngine engine = new UciEngine())
            {
                SearchLimits shortLimits = engine.ParseLimits("go movetime 20");
                Equal(18L, shortLimits.SoftTimeMilliseconds,
                    "short fixed-movetime soft budget");
                Equal(20L, shortLimits.HardTimeMilliseconds,
                    "short fixed-movetime hard budget");

                SearchLimits longLimits = engine.ParseLimits("go movetime 1000");
                Equal(980L, longLimits.SoftTimeMilliseconds,
                    "long fixed-movetime soft budget");
                Equal(1000L, longLimits.HardTimeMilliseconds,
                    "long fixed-movetime hard budget");

                engine.HandleCommand("setoption name Move Overhead value 0");
                SearchLimits exactLimits = engine.ParseLimits("go movetime 20");
                Equal(20L, exactLimits.SoftTimeMilliseconds,
                    "zero-overhead fixed-movetime soft budget");
            }
        }

        private static void AutoTuneSelectsDeterministicHardwareProfile()
        {
            using (UciEngine engine = new UciEngine())
            {
                HardwareProfile expected = HardwareProfilePolicy.Select(
                    engine.HardwareTopologyForValidation);
                StringWriter output = new StringWriter();
                TextWriter previousOutput = Console.Out;
                try
                {
                    Console.SetOut(output);
                    engine.HandleCommand("setoption name Auto Tune value true");
                    engine.HandleCommand("isready");
                }
                finally
                {
                    Console.SetOut(previousOutput);
                }

                int expectedThreads = expected.Threads;
                int expectedHash = expected.HashMegabytes;
                True(engine.AutoTuneForValidation, "auto tune enabled state");
                Equal(expectedThreads, engine.ThreadCountForValidation,
                    "auto tune thread profile");
                Equal(expectedHash, engine.HashMegabytesForValidation,
                    "auto tune hash profile");
                Equal(expectedHash, engine.AllocatedHashMegabytesForValidation,
                    "auto tune allocated hash profile");
                string transcript = output.ToString();
                string topologyFields = engine.HardwareTopologyForValidation.ToUciFields();
                True(transcript.IndexOf(
                    "info string auto tune policy hardware-profile-v1 " + topologyFields,
                    StringComparison.Ordinal) >= 0,
                    "auto tune emits machine-parseable topology fields");
                True(transcript.IndexOf(
                    "info string topology policy hardware-profile-v1 " + topologyFields,
                    StringComparison.Ordinal) >= 0,
                    "isready emits machine-parseable topology fields");

                engine.HandleCommand("setoption name Threads value 1");
                False(engine.AutoTuneForValidation,
                    "manual thread override disables auto tune state");
                Equal(1, engine.ThreadCountForValidation,
                    "manual thread override after auto tune");

                engine.HandleCommand("setoption name Auto Tune value true");
                engine.HandleCommand("setoption name Hash value 96");
                False(engine.AutoTuneForValidation,
                    "manual hash override disables auto tune state");
                Equal(96, engine.HashMegabytesForValidation,
                    "manual hash override after auto tune");
            }
        }

        private static void PassedPawnKingProximityOptionPropagates()
        {
            using (UciEngine engine = new UciEngine())
            {
                True(engine.PassedPawnKingProximityForValidation,
                    "UCI passed-pawn option defaults on");
                True(engine.PassedPawnKingProximityWorkersMatchForValidation,
                    "default passed-pawn option worker state");

                StringWriter output = new StringWriter();
                TextWriter previousOutput = Console.Out;
                try
                {
                    Console.SetOut(output);
                    engine.HandleCommand("uci");
                }
                finally
                {
                    Console.SetOut(previousOutput);
                }
                True(output.ToString().IndexOf(
                    "option name Passed Pawn King Proximity type check default true",
                    StringComparison.Ordinal) >= 0,
                    "UCI advertises default-on passed-pawn option");

                engine.HandleCommand(
                    "setoption name Passed Pawn King Proximity value false");
                False(engine.PassedPawnKingProximityForValidation,
                    "UCI passed-pawn option disabled state");
                True(engine.PassedPawnKingProximityWorkersMatchForValidation,
                    "existing workers receive disabled passed-pawn option");

                engine.HandleCommand("setoption name Threads value 3");
                Equal(3, engine.ThreadCountForValidation,
                    "passed-pawn propagation helper count");
                True(engine.PassedPawnKingProximityWorkersMatchForValidation,
                    "new helpers inherit disabled passed-pawn option");

                engine.HandleCommand(
                    "setoption name Passed Pawn King Proximity value true");
                True(engine.PassedPawnKingProximityForValidation,
                    "UCI passed-pawn option restored state");
                True(engine.PassedPawnKingProximityWorkersMatchForValidation,
                    "restored passed-pawn option reaches all workers");
            }
        }

        private static void HardwareTopologyParsesCpuSets()
        {
            const int recordSize = 32;
            byte[] buffer = new byte[recordSize * 6];
            WriteCpuSetRecord(buffer, recordSize * 0, 100, 0, 0, 0, 0, 0, 0);
            WriteCpuSetRecord(buffer, recordSize * 1, 101, 0, 1, 0, 0, 0, 0);
            WriteCpuSetRecord(buffer, recordSize * 2, 102, 0, 2, 1, 0, 1, 0);
            WriteCpuSetRecord(buffer, recordSize * 3, 103, 0, 3, 1, 0, 1, 0);
            WriteCpuSetRecord(buffer, recordSize * 4, 104, 1, 0, 0, 0, 2, 2);
            WriteCpuSetRecord(buffer, recordSize * 5, 105, 1, 1, 1, 0, 2, 6);

            HardwareTopologySnapshot snapshot;
            True(HardwareTopologySnapshot.TryParseCpuSetBuffer(
                buffer, 4, out snapshot), "synthetic CPU Sets buffer parses");
            Equal(HardwareTopologySnapshot.WindowsCpuSetsSource, snapshot.Source,
                "CPU Sets topology source");
            Equal(6, snapshot.LogicalProcessorCount, "CPU Sets logical processors");
            Equal(4, snapshot.AvailableLogicalProcessorCount,
                "CPU Sets availability honors allocation flags and runtime budget");
            Equal(4, snapshot.PhysicalCoreCount, "CPU Sets physical cores");
            Equal(2, snapshot.ProcessorGroupCount, "CPU Sets processor groups");
            Equal(2, snapshot.NumaNodeCount, "CPU Sets NUMA nodes");
            Equal(3, snapshot.EfficiencyClassCount, "CPU Sets efficiency classes");
            Equal(
                "source windows-cpu-sets logical 6 available 4 physical 4 groups 2 numa 2 efficiency-classes 3 memory-mib 0",
                snapshot.ToUciFields(),
                "CPU Sets machine-readable UCI fields");

            byte[] malformed = new byte[8];
            HardwareTopologySnapshot ignored;
            False(HardwareTopologySnapshot.TryParseCpuSetBuffer(
                malformed, 4, out ignored), "malformed CPU Sets record is rejected");
        }

        private static void HardwareProfilePolicyIsDeterministic()
        {
            HardwareProfile single = HardwareProfilePolicy.Select(
                HardwareTopologySnapshot.CreateEnvironmentFallback(1));
            Equal(1, single.Threads, "single-logical profile threads");
            Equal(32, single.HashMegabytes, "single-logical profile hash");

            HardwareProfile four = HardwareProfilePolicy.Select(
                new HardwareTopologySnapshot("synthetic", 8, 4, 4, 1, 1, 1));
            Equal(4, four.Threads, "restricted profile threads");
            Equal(128, four.HashMegabytes, "restricted profile hash");

            HardwareProfile hostClass = HardwareProfilePolicy.Select(
                new HardwareTopologySnapshot("synthetic", 16, 16, 8, 1, 1, 1));
            Equal(16, hostClass.Threads, "eight-core SMT profile threads");
            Equal(512, hostClass.HashMegabytes, "eight-core SMT profile hash");

            HardwareProfile memoryBound = HardwareProfilePolicy.Select(
                new HardwareTopologySnapshot(
                    "synthetic", 16, 16, 8, 1, 1, 1, 4096));
            Equal(16, memoryBound.Threads, "memory-bound profile threads");
            Equal(256, memoryBound.HashMegabytes,
                "memory-bound profile reserves at least fifteen-sixteenths of RAM");

            HardwareProfile capped = HardwareProfilePolicy.Select(
                new HardwareTopologySnapshot("synthetic", 128, 96, 64, 2, 2, 2));
            Equal(32, capped.Threads, "large profile thread cap");
            Equal(512, capped.HashMegabytes, "large profile hash cap");
        }

        private static void WriteCpuSetRecord(
            byte[] buffer,
            int offset,
            uint id,
            ushort group,
            byte logicalProcessorIndex,
            byte coreIndex,
            byte numaNodeIndex,
            byte efficiencyClass,
            byte flags)
        {
            WriteUInt32(buffer, offset, 32);
            WriteUInt32(buffer, offset + 4, 0);
            WriteUInt32(buffer, offset + 8, id);
            buffer[offset + 12] = (byte)group;
            buffer[offset + 13] = (byte)(group >> 8);
            buffer[offset + 14] = logicalProcessorIndex;
            buffer[offset + 15] = coreIndex;
            buffer[offset + 17] = numaNodeIndex;
            buffer[offset + 18] = efficiencyClass;
            buffer[offset + 19] = flags;
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void TranspositionTableHashBudgetIsAccurate()
        {
            Searcher searcher = new Searcher(1);
            Equal(1, searcher.AllocatedHashMegabytesForValidation,
                "one-megabyte transposition table allocation");
            searcher.ResizeHash(3);
            Equal(2, searcher.AllocatedHashMegabytesForValidation,
                "non-power-of-two hash rounds down within its budget");
            searcher.ResizeHash(8);
            Equal(8, searcher.AllocatedHashMegabytesForValidation,
                "power-of-two hash allocation matches its UCI budget");
        }

        private static void SearchRegressionSignatures()
        {
            AssertSearchSignature(Board.StartFen, 7, "d2d3", 20, 36000UL);
            AssertSearchSignature(
                "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
                7, "e2a6", -29, 120000UL);
            AssertSearchSignature(
                "8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1",
                7, "b4c4", 76, 20000UL);
        }

        private static void AssertSearchSignature(
            string fen,
            int depth,
            string expectedMove,
            int expectedScore,
            ulong maximumNodes)
        {
            SearchResult result = Search(Position.FromFen(fen), depth);
            Equal(depth, result.Depth, "completed search depth");
            Equal(expectedMove, result.BestMove.ToUci(), "search signature best move");
            Equal(expectedScore, result.Score, "search signature score");
            True(result.Nodes <= maximumNodes,
                "search signature exceeded node ceiling: " + result.Nodes + " > " + maximumNodes);
        }

        private static SearchResult Search(Position position, int depth)
        {
            return Search(new Searcher(8), position, depth);
        }

        private static SearchResult Search(Searcher searcher, Position position, int depth)
        {
            SearchLimits limits = new SearchLimits
            {
                Depth = depth,
                Infinite = true,
                SoftTimeMilliseconds = long.MaxValue,
                HardTimeMilliseconds = long.MaxValue
            };
            return searcher.Search(position, new List<ulong> { position.Key }, limits, null);
        }

        private static void VerifyRoundTrip(Position position, int depth)
        {
            string beforeFen = position.ToFen();
            ulong beforeKey = position.Key;
            Equal(beforeKey, position.RecomputeKeyForValidation(), "incremental key before move");
            ulong expectedWhite = 0UL;
            ulong expectedBlack = 0UL;
            for (int piece = 0; piece < 6; ++piece)
                expectedWhite |= position.PieceBitboard((Piece)piece);
            for (int piece = 6; piece < 12; ++piece)
                expectedBlack |= position.PieceBitboard((Piece)piece);
            Equal(expectedWhite, position.Occupied(true), "cached white occupancy");
            Equal(expectedBlack, position.Occupied(false), "cached black occupancy");
            Equal(expectedWhite | expectedBlack, position.Occupied(), "cached total occupancy");
            for (int square = 0; square < 64; ++square)
            {
                Piece mailboxPiece = position.PieceAt(square);
                Piece bitboardPiece = Piece.None;
                ulong squareBit = Board.Bit(square);
                for (int piece = 0; piece < 12; ++piece)
                {
                    if ((position.PieceBitboard((Piece)piece) & squareBit) != 0UL)
                    {
                        bitboardPiece = (Piece)piece;
                        break;
                    }
                }
                Equal(bitboardPiece, mailboxPiece, "mailbox square " + square);
            }
            if (depth > 0)
            {
                Move[] moves = new Move[Position.MaximumMoves];
                int count = position.GenerateLegalMoves(moves);
                for (int i = 0; i < count; ++i)
                {
                    UndoState undo = position.MakeMove(moves[i]);
                    Equal(position.Key, position.RecomputeKeyForValidation(), "incremental key after " + moves[i].ToUci());
                    VerifyRoundTrip(position, depth - 1);
                    position.UnmakeMove(undo);
                    Equal(beforeFen, position.ToFen(), "unmake FEN after " + moves[i].ToUci());
                    Equal(beforeKey, position.Key, "unmake key after " + moves[i].ToUci());
                }
            }
        }

        private static bool ContainsMove(Position position, string uci)
        {
            Move[] moves = new Move[Position.MaximumMoves];
            int count = position.GenerateLegalMoves(moves);
            for (int i = 0; i < count; ++i)
            {
                if (moves[i].ToUci() == uci)
                    return true;
            }
            return false;
        }

        private static ulong ReferenceSlider(int square, ulong occupied, bool bishop)
        {
            int[] fileDeltas = bishop ? new[] { 1, 1, -1, -1 } : new[] { 1, -1, 0, 0 };
            int[] rankDeltas = bishop ? new[] { 1, -1, 1, -1 } : new[] { 0, 0, 1, -1 };
            ulong attacks = 0UL;
            for (int direction = 0; direction < 4; ++direction)
            {
                int file = Board.FileOf(square) + fileDeltas[direction];
                int rank = Board.RankOf(square) + rankDeltas[direction];
                while (Board.OnBoard(file, rank))
                {
                    ulong target = Board.Bit(rank * 8 + file);
                    attacks |= target;
                    if ((occupied & target) != 0UL)
                        break;
                    file += fileDeltas[direction];
                    rank += rankDeltas[direction];
                }
            }
            return attacks;
        }

        private static ulong NextRandom(ref ulong state)
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong value = state;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }

        private static void EqualMoveSets(
            Move[] first,
            int firstCount,
            Move[] second,
            int secondCount,
            string message)
        {
            Equal(secondCount, firstCount, message + " count");
            HashSet<uint> expected = new HashSet<uint>();
            for (int i = 0; i < secondCount; ++i)
                expected.Add(second[i].Data);
            for (int i = 0; i < firstCount; ++i)
            {
                if (!expected.Remove(first[i].Data))
                    throw new InvalidOperationException(message + ": unexpected move " + first[i].ToUci());
            }
            Equal(0, expected.Count, message + " missing moves");
        }

        private static void Perft(string fen, int depth, ulong expected)
        {
            Position position = Position.FromFen(fen);
            ulong actual = position.Perft(depth);
            Equal(expected, actual, "perft depth " + depth + " for " + fen);
        }

        private static void True(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Assertion failed: " + message);
        }

        private static void False(bool value, string message) { True(!value, message); }

        private static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new InvalidOperationException(message + ": expected " + expected + ", got " + actual);
        }

        private static void EqualArrays(int[] expected, int[] actual, string message)
        {
            Equal(expected.Length, actual.Length, message + " length");
            for (int index = 0; index < expected.Length; ++index)
                Equal(expected[index], actual[index], message + " neuron " + index);
        }

        private static void EqualArrays(short[] expected, short[] actual, string message)
        {
            Equal(expected.Length, actual.Length, message + " length");
            for (int index = 0; index < expected.Length; ++index)
                Equal(expected[index], actual[index], message + " neuron " + index);
        }

        private static void EqualArrays(long[] expected, long[] actual, string message)
        {
            Equal(expected.Length, actual.Length, message + " length");
            for (int index = 0; index < expected.Length; ++index)
                Equal(expected[index], actual[index], message + " bucket " + index);
        }

        private static void Throws(Action action)
        {
            try
            {
                action();
            }
            catch (ArgumentException)
            {
                return;
            }
            throw new InvalidOperationException("Expected ArgumentException");
        }

        private static void ThrowsInvalidData(Action action)
        {
            try
            {
                action();
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new InvalidOperationException("Expected InvalidDataException");
        }

        private static void ThrowsInvalidOperation(Action action)
        {
            try
            {
                action();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("Expected InvalidOperationException");
        }
    }
}
