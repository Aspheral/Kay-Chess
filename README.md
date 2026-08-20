# Kay Chess

Kay 0.4.0 is a C# UCI chess engine targeting .NET 8. This repository snapshot
contains the engine source, its complete test program, the .NET solution, a
Windows fallback builder, and the deterministic magic table generator.

## Current state

The portable and native test suites each pass 55 of 55 tests. The build also
passes a UCI handshake and search smoke test on both runtime paths.

Kay's current local engineering estimates are 2384.45 at one thread, 2420.41
at four threads, and 2521.42 with the validated Auto Tune profile on the test
machine. These are local estimates tied to the measured hardware and testing
conditions. They are not universal ratings, and Kay has not reached 4000 Elo.

The current source includes two recent correctness repairs. En passant now
affects repetition identity only when at least one legal capture exists. Mate
and stalemate are also preserved at the maximum search ply. These repairs do
not change Kay's Elo estimate.

Auto Tune detects available processor and memory resources, then selects a
thread count and hash size for the current machine. It does not promise a fixed
nodes per second result because search throughput depends on the processor,
runtime, position, thread count, and time control.

## Build and test

With the .NET 8 SDK installed:

```powershell
dotnet build engine/Kay.sln -c Release
dotnet run --project engine/KayChess.Tests/KayChess.Tests.csproj -c Release
```

The repository also includes a Windows fallback builder for systems with the
Roslyn compiler and .NET 8 runtime but without the full SDK:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File engine/build-csharp.ps1 -Configuration Release
```

Generated build output is intentionally excluded from source control.

## Run Kay

After a normal .NET build:

```powershell
dotnet run --project engine/KayChess/KayChess.csproj -c Release
```

Kay speaks the standard UCI protocol. Auto Tune is optional and can be enabled
from a compatible chess interface with:

```text
setoption name Auto Tune value true
```

Manual `Threads` or `Hash` settings disable the automatic profile so explicit
resource choices remain under the user's control.

## Neural evaluation

The source contains a dormant Kay owned KAYP neural evaluation foundation. No
trained KAYP weights are included, and that path is not connected to the live
evaluation, search, or UCI interface. It changes neither Elo nor normal search
speed in this release.

No generated binaries, model weights, Stockfish source, private datasets, or
unfinished production training work are included in this snapshot.

## Project goal

The long term research target is a defensible 4000 or higher estimated Elo.
After that target is reached, Kay will be tested against the strongest current
Stockfish available at that time. The final gate will require at least ten Kay
checkmate wins and at least ten such wins for every Kay draw or loss.

## License and development status

This project is still under active development and has not yet reached its
intended functionality or quality goals.

For the time being, please avoid redistributing, republishing, or creating
independent releases of the project.

The source code is public primarily for development, transparency, testing,
and contribution. Experimenting with it and learning from it is welcome. The
request is simply that unfinished versions are not presented as the completed
project.

A proper open source license will be selected once the project reaches a
sufficiently complete and stable state.

Copyright © 2026 Kay Chess. All rights reserved.
