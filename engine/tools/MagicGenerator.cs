using System;
using System.Text;
using System.Threading.Tasks;

internal static class MagicGenerator
{
    private static readonly int[] BishopFileDeltas = { 1, 1, -1, -1 };
    private static readonly int[] BishopRankDeltas = { 1, -1, 1, -1 };
    private static readonly int[] RookFileDeltas = { 1, -1, 0, 0 };
    private static readonly int[] RookRankDeltas = { 0, 0, 1, -1 };

    public static int Main()
    {
        ulong[] bishopMagics = new ulong[64];
        ulong[] rookMagics = new ulong[64];
        Parallel.Invoke(
            delegate { FindSet(bishopMagics, true); },
            delegate { FindSet(rookMagics, false); });
        Console.WriteLine(Format("BishopMagics", bishopMagics));
        Console.WriteLine();
        Console.WriteLine(Format("RookMagics", rookMagics));
        return 0;
    }

    private static void FindSet(ulong[] destination, bool bishop)
    {
        Parallel.For(0, 64, square =>
        {
            destination[square] = FindMagic(square, bishop);
            Console.Error.WriteLine((bishop ? "bishop " : "rook ") + square + " complete");
        });
    }

    private static ulong FindMagic(int square, bool bishop)
    {
        int[] fileDeltas = bishop ? BishopFileDeltas : RookFileDeltas;
        int[] rankDeltas = bishop ? BishopRankDeltas : RookRankDeltas;
        ulong mask = RelevantMask(square, fileDeltas, rankDeltas);
        int bits = PopCount(mask);
        int count = 1 << bits;
        ulong[] occupancies = new ulong[count];
        ulong[] attacks = new ulong[count];
        for (int index = 0; index < count; ++index)
        {
            occupancies[index] = Deposit(index, mask);
            attacks[index] = SlidingAttacks(square, occupancies[index], fileDeltas, rankDeltas);
        }

        ulong[] used = new ulong[count];
        int[] stamps = new int[count];
        int epoch = 0;
        ulong randomState = 0x9E3779B97F4A7C15UL
            ^ ((ulong)square * 0xBF58476D1CE4E5B9UL)
            ^ (bishop ? 0xB15B0A4D5EED1234UL : 0xA00C5EED98765432UL);
        while (true)
        {
            ulong magic = Next(ref randomState) & Next(ref randomState) & Next(ref randomState);
            if (PopCount((mask * magic) & 0xFF00000000000000UL) < 6)
                continue;

            if (++epoch == int.MaxValue)
            {
                Array.Clear(stamps, 0, stamps.Length);
                epoch = 1;
            }
            bool collision = false;
            int shift = 64 - bits;
            for (int index = 0; index < count; ++index)
            {
                int key = (int)((occupancies[index] * magic) >> shift);
                if (stamps[key] != epoch)
                {
                    stamps[key] = epoch;
                    used[key] = attacks[index];
                }
                else if (used[key] != attacks[index])
                {
                    collision = true;
                    break;
                }
            }
            if (!collision)
                return magic;
        }
    }

    private static string Format(string name, ulong[] values)
    {
        StringBuilder text = new StringBuilder();
        text.Append("private static readonly ulong[] ").Append(name).AppendLine(" =")
            .AppendLine("{");
        for (int index = 0; index < values.Length; ++index)
        {
            text.Append("    0x").Append(values[index].ToString("X16")).Append("UL");
            text.AppendLine(index + 1 == values.Length ? string.Empty : ",");
        }
        return text.Append("};").ToString();
    }

    private static ulong RelevantMask(int square, int[] fileDeltas, int[] rankDeltas)
    {
        ulong mask = 0UL;
        int sourceFile = square & 7;
        int sourceRank = square >> 3;
        for (int direction = 0; direction < 4; ++direction)
        {
            int file = sourceFile + fileDeltas[direction];
            int rank = sourceRank + rankDeltas[direction];
            while (OnBoard(file, rank))
            {
                int nextFile = file + fileDeltas[direction];
                int nextRank = rank + rankDeltas[direction];
                if (!OnBoard(nextFile, nextRank))
                    break;
                mask |= 1UL << (rank * 8 + file);
                file = nextFile;
                rank = nextRank;
            }
        }
        return mask;
    }

    private static ulong SlidingAttacks(int square, ulong occupied, int[] fileDeltas, int[] rankDeltas)
    {
        ulong attacks = 0UL;
        int sourceFile = square & 7;
        int sourceRank = square >> 3;
        for (int direction = 0; direction < 4; ++direction)
        {
            int file = sourceFile + fileDeltas[direction];
            int rank = sourceRank + rankDeltas[direction];
            while (OnBoard(file, rank))
            {
                ulong target = 1UL << (rank * 8 + file);
                attacks |= target;
                if ((occupied & target) != 0UL)
                    break;
                file += fileDeltas[direction];
                rank += rankDeltas[direction];
            }
        }
        return attacks;
    }

    private static ulong Deposit(int index, ulong mask)
    {
        ulong occupied = 0UL;
        int inputBit = 0;
        while (mask != 0UL)
        {
            ulong bit = mask & unchecked(0UL - mask);
            mask &= mask - 1;
            if ((index & (1 << inputBit)) != 0)
                occupied |= bit;
            ++inputBit;
        }
        return occupied;
    }

    private static int PopCount(ulong value)
    {
        value -= (value >> 1) & 0x5555555555555555UL;
        value = (value & 0x3333333333333333UL) + ((value >> 2) & 0x3333333333333333UL);
        value = (value + (value >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
        return (int)((value * 0x0101010101010101UL) >> 56);
    }

    private static ulong Next(ref ulong state)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        return state * 0x2545F4914F6CDD1DUL;
    }

    private static bool OnBoard(int file, int rank)
    {
        return (uint)file < 8U && (uint)rank < 8U;
    }
}
