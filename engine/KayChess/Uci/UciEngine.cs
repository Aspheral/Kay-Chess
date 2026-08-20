using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using KayChess.Core;
using KayChess.Hardware;
using KayChess.Search;

namespace KayChess.Uci
{
    public sealed class UciEngine : IDisposable
    {
        private const int MaximumThreads = HardwareProfilePolicy.MaximumThreads;

        private sealed class SearchHelper : IDisposable
        {
            private readonly AutoResetEvent _start = new AutoResetEvent(false);
            private readonly ManualResetEvent _completed = new ManualResetEvent(true);
            private readonly Thread _thread;
            private readonly int _rootMoveOffset;
            private volatile bool _shutdown;
            private Position _position;
            private List<ulong> _history;
            private SearchLimits _limits;
            private byte _generation;

            internal readonly Searcher Engine;
            internal SearchResult Result;
            internal Exception Error;

            internal SearchHelper(Searcher engine, int rootMoveOffset)
            {
                Engine = engine;
                _rootMoveOffset = rootMoveOffset;
                _thread = new Thread(Run);
                _thread.IsBackground = true;
                _thread.Name = "Kay helper " + rootMoveOffset.ToString(CultureInfo.InvariantCulture);
                _thread.Start();
            }

            internal void Start(
                Position position,
                List<ulong> history,
                SearchLimits limits,
                byte generation)
            {
                if (!_completed.WaitOne(0))
                    throw new InvalidOperationException("parallel helper is already searching");
                _position = position;
                _history = history;
                _limits = limits;
                _generation = generation;
                Result = null;
                Error = null;
                _completed.Reset();
                _start.Set();
            }

            internal void Wait()
            {
                _completed.WaitOne();
            }

            private void Run()
            {
                while (true)
                {
                    _start.WaitOne();
                    if (_shutdown)
                        return;
                    try
                    {
                        Result = Engine.SearchShared(
                            _position,
                            _history,
                            _limits,
                            null,
                            _rootMoveOffset,
                            _generation);
                    }
                    catch (Exception error)
                    {
                        Error = error;
                    }
                    finally
                    {
                        _completed.Set();
                    }
                }
            }

            public void Dispose()
            {
                Engine.Stop();
                _shutdown = true;
                _start.Set();
                _thread.Join();
                _start.Dispose();
                _completed.Dispose();
            }
        }

        private readonly object _outputLock = new object();
        private readonly HardwareTopologySnapshot _hardwareTopology;
        private readonly Searcher _searcher;
        private readonly List<Searcher> _searchers;
        private readonly List<SearchHelper> _helpers;
        private Position _position;
        private List<ulong> _history;
        private Thread _worker;
        private CancellationTokenSource _searchCancellation;
        private int _hashMegabytes;
        private int _threadCount;
        private int _moveOverheadMilliseconds;
        private NnueNetwork _nnueNetwork;
        private int _nnueBlendPercent;
        private bool _nnueResidualMode;
        private bool _passedPawnKingProximity;
        private bool _autoTune;
        private bool _disposed;

        public UciEngine()
            : this(HardwareTopologySnapshot.Capture())
        {
        }

        internal UciEngine(HardwareTopologySnapshot hardwareTopology)
        {
            if (hardwareTopology == null)
                throw new ArgumentNullException("hardwareTopology");
            _hardwareTopology = hardwareTopology;
            _hashMegabytes = 64;
            _threadCount = 1;
            _moveOverheadMilliseconds = 20;
            _nnueBlendPercent = 100;
            _nnueResidualMode = false;
            _passedPawnKingProximity = true;
            _position = Position.FromFen(Board.StartFen);
            _history = new List<ulong> { _position.Key };
            _searcher = new Searcher(_hashMegabytes);
            _searchers = new List<Searcher> { _searcher };
            _helpers = new List<SearchHelper>();
        }

        public void Run()
        {
            string command;
            while ((command = Console.ReadLine()) != null)
            {
                if (!HandleCommand(command.Trim()))
                    break;
            }
            StopSearch();
        }

        public bool HandleCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
                return true;

            if (command == "uci")
            {
                Send("id name " + EngineInfo.DisplayName);
                Send("id author Chess Kay Research");
                Send("option name Hash type spin default 64 min 1 max "
                    + Searcher.MaximumHashMegabytes.ToString(CultureInfo.InvariantCulture));
                Send("option name Threads type spin default 1 min 1 max "
                    + MaximumThreads.ToString(CultureInfo.InvariantCulture));
                Send("option name Move Overhead type spin default 20 min 0 max 5000");
                Send("option name EvalFile type string default <empty>");
                Send("option name NNUE Blend type spin default 100 min 0 max 100");
                Send("option name NNUE Residual type check default false");
                Send("option name Passed Pawn King Proximity type check default true");
                Send("option name Auto Tune type check default false");
                Send("option name Clear Hash type button");
                Send("info string sliding attacks "
                    + (Bitboards.HardwarePextAvailable ? "bmi2-pext" : "magic"));
                Send("info string nnue accumulator simd" + NnueNetwork.AccumulatorVectorWidth.ToString(CultureInfo.InvariantCulture));
                Send("uciok");
            }
            else if (command == "isready")
            {
                EndgameBitbases.EnsureInitialized();
                Send("info string resources threads "
                    + _threadCount.ToString(CultureInfo.InvariantCulture)
                    + " hash " + _hashMegabytes.ToString(CultureInfo.InvariantCulture)
                    + " allocated-hash "
                    + _searcher.AllocatedHashMegabytesForValidation.ToString(CultureInfo.InvariantCulture)
                    + " auto " + (_autoTune ? "true" : "false"));
                Send("info string topology policy " + HardwareProfilePolicy.Version
                    + " " + _hardwareTopology.ToUciFields());
                Send("readyok");
            }
            else if (command.StartsWith("setoption", StringComparison.Ordinal))
            {
                SetOption(command);
            }
            else if (command.StartsWith("position", StringComparison.Ordinal))
            {
                SetPosition(command);
            }
            else if (command.StartsWith("go", StringComparison.Ordinal))
            {
                StartSearch(command);
            }
            else if (command == "stop")
            {
                StopSearch();
            }
            else if (command == "ucinewgame")
            {
                StopSearch();
                ClearSearchers();
                _position = Position.FromFen(Board.StartFen);
                _history = new List<ulong> { _position.Key };
            }
            else if (command.StartsWith("perft ", StringComparison.Ordinal))
            {
                RunPerft(command.Substring(6));
            }
            else if (command == "d")
            {
                Send("Fen: " + _position.ToFen());
                Send("Key: " + _position.Key.ToString("X16", CultureInfo.InvariantCulture));
            }
            else if (command == "eval")
            {
                Send("info string evaluation " + _searcher.Evaluate(_position).ToString(CultureInfo.InvariantCulture)
                    + " cp " + (_searcher.UsingNnue ? "nnue" : "handcrafted"));
            }
            else if (command == "quit")
            {
                StopSearch();
                return false;
            }
            return true;
        }

        public void StopSearch()
        {
            CancellationTokenSource cancellation = _searchCancellation;
            if (cancellation != null)
                cancellation.Cancel();
            for (int index = 0; index < _searchers.Count; ++index)
                _searchers[index].Stop();
            Thread worker = _worker;
            if (worker != null && worker.IsAlive && worker != Thread.CurrentThread)
                worker.Join();
            _worker = null;
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;
            if (cancellation != null)
                cancellation.Dispose();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            StopSearch();
            for (int index = 0; index < _helpers.Count; ++index)
                _helpers[index].Dispose();
            _helpers.Clear();
            _disposed = true;
        }

        private void SetOption(string command)
        {
            StopSearch();
            int nameIndex = command.IndexOf("name ", StringComparison.Ordinal);
            if (nameIndex < 0)
                return;
            int valueIndex = command.IndexOf(" value ", nameIndex, StringComparison.Ordinal);
            string name = valueIndex < 0
                ? command.Substring(nameIndex + 5).Trim()
                : command.Substring(nameIndex + 5, valueIndex - nameIndex - 5).Trim();
            string value = valueIndex < 0 ? string.Empty : command.Substring(valueIndex + 7).Trim();

            int parsed;
            if (string.Equals(name, "Hash", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    int requestedHash = Clamp(parsed, 1, Searcher.MaximumHashMegabytes);
                    try
                    {
                        _searcher.ResizeHash(requestedHash);
                        _hashMegabytes = requestedHash;
                        _autoTune = false;
                    }
                    catch (OutOfMemoryException)
                    {
                        Send("info string hash resize failed; previous hash retained");
                    }
                }
                else
                {
                    Send("info string invalid Hash value");
                }
            }
            else if (string.Equals(name, "Move Overhead", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    _moveOverheadMilliseconds = Clamp(parsed, 0, 5000);
                else
                    Send("info string invalid Move Overhead value");
            }
            else if (string.Equals(name, "Threads", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    ConfigureThreads(Clamp(parsed, 1, MaximumThreads));
                    _autoTune = false;
                }
                else
                    Send("info string invalid Threads value");
            }
            else if (string.Equals(name, "EvalFile", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(value) || string.Equals(value, "<empty>", StringComparison.OrdinalIgnoreCase))
                {
                    _nnueNetwork = null;
                    SetNnueForAll(null);
                    Send("info string using handcrafted evaluation");
                }
                else
                {
                    try
                    {
                        NnueNetwork network = NnueNetwork.Load(value);
                        _nnueNetwork = network;
                        SetNnueForAll(network);
                        Send("info string loaded NNUE " + Sanitize(Path.GetFileName(value))
                            + " hidden " + network.HiddenSize.ToString(CultureInfo.InvariantCulture));
                    }
                    catch (Exception error)
                    {
                        Send("info string NNUE load error: " + Sanitize(error.Message));
                    }
                }
            }
            else if (string.Equals(name, "NNUE Blend", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    _nnueBlendPercent = Clamp(parsed, 0, 100);
                    for (int index = 0; index < _searchers.Count; ++index)
                        _searchers[index].SetNnueBlend(_nnueBlendPercent);
                }
                else
                    Send("info string invalid NNUE Blend value");
            }
            else if (string.Equals(name, "NNUE Residual", StringComparison.OrdinalIgnoreCase))
            {
                bool enabled;
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = true;
                }
                else if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = false;
                }
                else
                {
                    Send("info string invalid NNUE Residual value");
                    return;
                }
                _nnueResidualMode = enabled;
                for (int index = 0; index < _searchers.Count; ++index)
                    _searchers[index].SetNnueResidual(enabled);
            }
            else if (string.Equals(
                name, "Passed Pawn King Proximity", StringComparison.OrdinalIgnoreCase))
            {
                bool enabled;
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = true;
                }
                else if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = false;
                }
                else
                {
                    Send("info string invalid Passed Pawn King Proximity value");
                    return;
                }
                _passedPawnKingProximity = enabled;
                for (int index = 0; index < _searchers.Count; ++index)
                    _searchers[index].SetPassedPawnKingProximity(enabled);
            }
            else if (string.Equals(name, "Auto Tune", StringComparison.OrdinalIgnoreCase))
            {
                bool enabled;
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = true;
                }
                else if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = false;
                }
                else
                {
                    Send("info string invalid Auto Tune value");
                    return;
                }
                _autoTune = enabled;
                if (enabled)
                    ApplyHardwareProfile();
                else
                    Send("info string auto tune disabled; current manual settings retained");
            }
            else if (string.Equals(name, "Clear Hash", StringComparison.OrdinalIgnoreCase))
            {
                ClearSearchers();
            }
        }

        private void ApplyHardwareProfile()
        {
            HardwareProfile profile = HardwareProfilePolicy.Select(_hardwareTopology);
            int threads = profile.Threads;
            int hashMegabytes = profile.HashMegabytes;
            ConfigureThreads(threads);
            int selectedHash = hashMegabytes;
            while (true)
            {
                try
                {
                    _searcher.ResizeHash(selectedHash);
                    break;
                }
                catch (OutOfMemoryException)
                {
                    if (selectedHash <= HardwareProfilePolicy.MinimumHashMegabytes)
                        throw;
                    selectedHash = Math.Max(
                        HardwareProfilePolicy.MinimumHashMegabytes,
                        selectedHash / 2);
                }
            }
            _hashMegabytes = selectedHash;
            _autoTune = true;
            Send("info string auto tune policy " + HardwareProfilePolicy.Version
                + " " + _hardwareTopology.ToUciFields()
                + " threads " + threads.ToString(CultureInfo.InvariantCulture)
                + " hash " + selectedHash.ToString(CultureInfo.InvariantCulture)
                + " allocated-hash "
                + _searcher.AllocatedHashMegabytesForValidation.ToString(CultureInfo.InvariantCulture)
                + " sliding " + (Bitboards.HardwarePextAvailable ? "bmi2-pext" : "magic")
                + " nnue-simd "
                + NnueNetwork.AccumulatorVectorWidth.ToString(CultureInfo.InvariantCulture));
        }

        internal int ThreadCountForValidation
        {
            get { return _threadCount; }
        }

        internal int HashMegabytesForValidation
        {
            get { return _hashMegabytes; }
        }

        internal bool AutoTuneForValidation
        {
            get { return _autoTune; }
        }

        internal bool PassedPawnKingProximityForValidation
        {
            get { return _passedPawnKingProximity; }
        }

        internal bool PassedPawnKingProximityWorkersMatchForValidation
        {
            get
            {
                for (int index = 0; index < _searchers.Count; ++index)
                {
                    if (_searchers[index].PassedPawnKingProximity
                        != _passedPawnKingProximity)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        internal int AllocatedHashMegabytesForValidation
        {
            get { return _searcher.AllocatedHashMegabytesForValidation; }
        }

        internal HardwareTopologySnapshot HardwareTopologyForValidation
        {
            get { return _hardwareTopology; }
        }

        private void ConfigureThreads(int threadCount)
        {
            while (_searchers.Count < threadCount)
            {
                int workerIndex = _searchers.Count;
                Searcher helper = new Searcher(_searcher);
                if (_nnueNetwork != null)
                    helper.SetNnue(_nnueNetwork);
                if (_nnueBlendPercent != 100)
                    helper.SetNnueBlend(_nnueBlendPercent);
                if (_nnueResidualMode)
                    helper.SetNnueResidual(true);
                helper.SetPassedPawnKingProximity(_passedPawnKingProximity);
                _searchers.Add(helper);
                _helpers.Add(new SearchHelper(helper, workerIndex * 7));
            }
            while (_searchers.Count > threadCount)
            {
                int helperIndex = _helpers.Count - 1;
                _helpers[helperIndex].Dispose();
                _helpers.RemoveAt(helperIndex);
                _searchers.RemoveAt(_searchers.Count - 1);
            }
            _threadCount = threadCount;
            ClearSearchers();
        }

        private void SetNnueForAll(NnueNetwork network)
        {
            for (int index = 0; index < _searchers.Count; ++index)
                _searchers[index].SetNnue(network);
        }

        private void ClearSearchers()
        {
            _searcher.Clear();
            for (int index = 1; index < _searchers.Count; ++index)
                _searchers[index].ClearLocalState();
        }

        private void SetPosition(string command)
        {
            StopSearch();
            try
            {
                string payload = command.Length > 8 ? command.Substring(8).Trim() : string.Empty;
                Position next;
                string movesText = string.Empty;
                if (payload.StartsWith("startpos", StringComparison.Ordinal))
                {
                    next = Position.FromFen(Board.StartFen);
                    string remainder = payload.Substring(8).Trim();
                    if (remainder.StartsWith("moves ", StringComparison.Ordinal))
                        movesText = remainder.Substring(6);
                    else if (remainder.Length != 0)
                        throw new ArgumentException("unexpected text after startpos");
                }
                else if (payload.StartsWith("fen ", StringComparison.Ordinal))
                {
                    string fenAndMoves = payload.Substring(4);
                    int movesIndex = fenAndMoves.IndexOf(" moves ", StringComparison.Ordinal);
                    string fen = movesIndex < 0 ? fenAndMoves : fenAndMoves.Substring(0, movesIndex);
                    movesText = movesIndex < 0 ? string.Empty : fenAndMoves.Substring(movesIndex + 7);
                    next = Position.FromFen(fen.Trim());
                }
                else
                {
                    throw new ArgumentException("position must specify startpos or fen");
                }

                List<ulong> nextHistory = new List<ulong> { next.Key };
                if (!string.IsNullOrWhiteSpace(movesText))
                {
                    string[] moves = movesText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < moves.Length; ++i)
                    {
                        Move move;
                        if (!next.TryParseUciMove(moves[i], out move))
                            throw new ArgumentException("illegal move " + moves[i]);
                        next.MakeMove(move);
                        nextHistory.Add(next.Key);
                    }
                }
                _position = next;
                _history = nextHistory;
            }
            catch (Exception error)
            {
                Send("info string position error: " + Sanitize(error.Message));
            }
        }

        private void StartSearch(string command)
        {
            StopSearch();
            SearchLimits limits;
            try
            {
                limits = ParseLimits(command);
            }
            catch (Exception error)
            {
                Send("info string go error: " + Sanitize(error.Message));
                return;
            }

            CancellationTokenSource cancellation = new CancellationTokenSource();
            _searchCancellation = cancellation;
            limits.CancellationToken = cancellation.Token;
            Position snapshot = _position.Clone();
            List<ulong> historySnapshot = new List<ulong>(_history);
            _worker = new Thread(delegate()
            {
                try
                {
                    SearchResult result = _threadCount == 1
                        ? _searcher.Search(snapshot, historySnapshot, limits, SendSearchInfo)
                        : RunParallelSearch(snapshot, historySnapshot, limits, cancellation);
                    Send("bestmove " + result.BestMove.ToUci());
                }
                catch (Exception error)
                {
                    Send("info string search error: " + Sanitize(error.Message));
                    Send("bestmove 0000");
                }
            });
            _worker.IsBackground = true;
            _worker.Name = "Kay search";
            _worker.Start();
        }

        private SearchResult RunParallelSearch(
            Position position,
            List<ulong> history,
            SearchLimits limits,
            CancellationTokenSource cancellation)
        {
            int workerCount = _searchers.Count;
            byte generation = _searcher.BeginSharedSearch();
            SearchResult[] results = new SearchResult[workerCount];
            SearchLimits perWorkerLimits = CopyLimitsForWorker(limits, workerCount);

            for (int helperIndex = 0; helperIndex < _helpers.Count; ++helperIndex)
            {
                _helpers[helperIndex].Start(
                    position.Clone(),
                    new List<ulong>(history),
                    perWorkerLimits,
                    generation);
            }

            try
            {
                results[0] = _searcher.SearchShared(
                    position,
                    history,
                    perWorkerLimits,
                    delegate(SearchInfo info)
                    {
                        info.Nodes = TotalNodesSearched();
                        SendSearchInfo(info);
                    },
                    0,
                    generation);
            }
            finally
            {
                cancellation.Cancel();
                for (int helperIndex = 0; helperIndex < _helpers.Count; ++helperIndex)
                    _helpers[helperIndex].Engine.Stop();
                for (int helperIndex = 0; helperIndex < _helpers.Count; ++helperIndex)
                {
                    SearchHelper helper = _helpers[helperIndex];
                    helper.Wait();
                    results[helperIndex + 1] = helper.Result;
                    if (helper.Error != null)
                    {
                        Send("info string helper search error: "
                            + Sanitize(helper.Error.Message));
                    }
                }
            }

            SearchResult selected = results[0];
            for (int index = 1; index < results.Length; ++index)
            {
                SearchResult candidate = results[index];
                if (candidate != null && !candidate.BestMove.IsNone
                    && (selected == null || candidate.Depth > selected.Depth))
                {
                    selected = candidate;
                }
            }
            if (selected == null)
                selected = new SearchResult();
            selected.Nodes = TotalNodesSearched();
            if (!ReferenceEquals(selected, results[0]) && !selected.BestMove.IsNone)
            {
                SendSearchInfo(new SearchInfo
                {
                    Depth = selected.Depth,
                    SelectiveDepth = selected.SelectiveDepth,
                    Score = selected.Score,
                    Nodes = selected.Nodes,
                    ElapsedMilliseconds = selected.ElapsedMilliseconds,
                    PrincipalVariation = selected.PrincipalVariation
                });
            }
            return selected;
        }

        private static SearchLimits CopyLimitsForWorker(SearchLimits source, int workerCount)
        {
            ulong nodes = source.Nodes;
            if (nodes != 0UL)
                nodes = Math.Max(1UL, (nodes + (ulong)workerCount - 1UL) / (ulong)workerCount);
            return new SearchLimits
            {
                Depth = source.Depth,
                Nodes = nodes,
                SoftTimeMilliseconds = source.SoftTimeMilliseconds,
                HardTimeMilliseconds = source.HardTimeMilliseconds,
                Infinite = source.Infinite,
                CancellationToken = source.CancellationToken
            };
        }

        private ulong TotalNodesSearched()
        {
            ulong total = 0UL;
            for (int index = 0; index < _searchers.Count; ++index)
                total += _searchers[index].NodesSearched;
            return total;
        }

        internal SearchLimits ParseLimits(string command)
        {
            SearchLimits limits = new SearchLimits();
            long whiteTime = -1;
            long blackTime = -1;
            long whiteIncrement = 0;
            long blackIncrement = 0;
            int movesToGo = 30;
            long moveTime = -1;
            bool hasClock = false;
            bool depthOrNodesOnly = false;

            string[] tokens = command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < tokens.Length; ++i)
            {
                string token = tokens[i];
                if (token == "infinite")
                {
                    limits.Infinite = true;
                }
                else if (token == "depth")
                {
                    limits.Depth = Clamp(ParseInt(tokens, ref i, token), 1, Searcher.MaximumPly - 1);
                    depthOrNodesOnly = true;
                }
                else if (token == "nodes")
                {
                    limits.Nodes = ParseUnsigned(tokens, ref i, token);
                    depthOrNodesOnly = true;
                }
                else if (token == "movetime")
                {
                    moveTime = Math.Max(1, ParseLong(tokens, ref i, token));
                    hasClock = true;
                }
                else if (token == "wtime") { whiteTime = ParseLong(tokens, ref i, token); hasClock = true; }
                else if (token == "btime") { blackTime = ParseLong(tokens, ref i, token); hasClock = true; }
                else if (token == "winc") whiteIncrement = ParseLong(tokens, ref i, token);
                else if (token == "binc") blackIncrement = ParseLong(tokens, ref i, token);
                else if (token == "movestogo") movesToGo = Math.Max(1, ParseInt(tokens, ref i, token));
            }

            if (limits.Infinite || (depthOrNodesOnly && !hasClock))
            {
                limits.Infinite = true;
                limits.SoftTimeMilliseconds = long.MaxValue;
                limits.HardTimeMilliseconds = long.MaxValue;
            }
            else if (moveTime >= 0)
            {
                // A fixed movetime is already a per-move budget. Applying the
                // full clock-safety overhead can collapse short laboratory or
                // GUI searches (the default 20 ms overhead previously turned
                // "go movetime 20" into a 1 ms soft limit). Retain a small
                // scheduling margin, capped at ten percent of the fixed budget.
                long fixedMoveOverhead = Math.Min(
                    (long)_moveOverheadMilliseconds,
                    moveTime / 10L);
                limits.SoftTimeMilliseconds = Math.Max(1, moveTime - fixedMoveOverhead);
                limits.HardTimeMilliseconds = Math.Max(1, moveTime);
            }
            else if (hasClock)
            {
                long remaining = _position.WhiteToMove ? whiteTime : blackTime;
                long increment = _position.WhiteToMove ? whiteIncrement : blackIncrement;
                if (remaining < 0)
                    remaining = 1000;
                long available = Math.Max(1, remaining - _moveOverheadMilliseconds);
                long budget = remaining / movesToGo + increment * 3 / 4;
                limits.SoftTimeMilliseconds = Math.Max(1, Math.Min(available, budget));
                limits.HardTimeMilliseconds = Math.Max(limits.SoftTimeMilliseconds,
                    Math.Min(available, Math.Max(budget * 3, remaining / 6)));
            }
            return limits;
        }

        private void SendSearchInfo(SearchInfo info)
        {
            StringBuilder line = new StringBuilder(256);
            line.Append("info depth ").Append(info.Depth)
                .Append(" seldepth ").Append(info.SelectiveDepth);
            AppendScore(line, info.Score);
            long elapsed = Math.Max(1, info.ElapsedMilliseconds);
            ulong nps = info.Nodes * 1000UL / (ulong)elapsed;
            line.Append(" nodes ").Append(info.Nodes)
                .Append(" nps ").Append(nps)
                .Append(" hashfull ").Append(_searcher.HashFullPermill())
                .Append(" time ").Append(info.ElapsedMilliseconds)
                .Append(" pv");
            for (int i = 0; i < info.PrincipalVariation.Length; ++i)
                line.Append(' ').Append(info.PrincipalVariation[i].ToUci());
            Send(line.ToString());
        }

        private static void AppendScore(StringBuilder line, int score)
        {
            if (score >= Searcher.MateScore - Searcher.MaximumPly)
            {
                int moves = (Searcher.MateScore - score + 1) / 2;
                line.Append(" score mate ").Append(moves);
            }
            else if (score <= -Searcher.MateScore + Searcher.MaximumPly)
            {
                int moves = -((Searcher.MateScore + score + 1) / 2);
                line.Append(" score mate ").Append(moves);
            }
            else
            {
                line.Append(" score cp ").Append(score);
            }
        }

        private void RunPerft(string depthText)
        {
            StopSearch();
            int depth;
            if (!int.TryParse(depthText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out depth)
                || depth < 0 || depth > 12)
            {
                Send("info string perft depth must be between 0 and 12");
                return;
            }
            try
            {
                long started = Environment.TickCount;
                ulong nodes = _position.Perft(depth);
                long elapsed = unchecked((uint)Environment.TickCount - (uint)started);
                Send("nodes " + nodes.ToString(CultureInfo.InvariantCulture) + " time " + elapsed.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                Send("info string perft error: " + Sanitize(error.Message));
            }
        }

        private void Send(string text)
        {
            lock (_outputLock)
            {
                Console.WriteLine(text);
            }
        }

        private static int ParseInt(string[] tokens, ref int index, string name)
        {
            long value = ParseLong(tokens, ref index, name);
            if (value < int.MinValue || value > int.MaxValue)
                throw new ArgumentException(name + " is outside the supported range");
            return (int)value;
        }

        private static long ParseLong(string[] tokens, ref int index, string name)
        {
            if (++index >= tokens.Length)
                throw new ArgumentException(name + " requires a value");
            long value;
            if (!long.TryParse(tokens[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException(name + " requires an integer value");
            return value;
        }

        private static ulong ParseUnsigned(string[] tokens, ref int index, string name)
        {
            if (++index >= tokens.Length)
                throw new ArgumentException(name + " requires a value");
            ulong value;
            if (!ulong.TryParse(tokens[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException(name + " requires a non-negative integer value");
            return value;
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return value < minimum ? minimum : (value > maximum ? maximum : value);
        }

        private static string Sanitize(string message)
        {
            return (message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
