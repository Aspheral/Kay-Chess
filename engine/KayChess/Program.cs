using KayChess.Uci;

namespace KayChess
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            using (UciEngine engine = new UciEngine())
                engine.Run();
            return 0;
        }
    }
}
