namespace KayChess.Core
{
    internal static class EndgameBitbases
    {
        internal static void EnsureInitialized()
        {
            KpkBitbase.EnsureInitialized();
            MajorPieceBitbase.EnsureInitialized();
        }

        internal static bool TryEvaluate(Position position, out int score)
        {
            return KpkBitbase.TryEvaluate(position, out score)
                || MajorPieceBitbase.TryEvaluate(position, out score);
        }
    }
}
