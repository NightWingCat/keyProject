namespace DinoPet;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();

        using var mutex = new Mutex(true, "DinoPet.SingleInstance", out bool first);
        if (!first) return 0;   // already running

        ApplicationConfiguration.Initialize();
        Application.Run(new App());
        return 0;
    }
}

static class SelfTest
{
    public static int Run()
    {
        int fails = 0;
        var lines = new List<string>();
        void Check(string name, bool ok) { lines.Add((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
        foreach (var (input, want) in new[] { ("나는 민수야", "민수"), ("내 이름은 서연이에요", "서연"), ("지우", "지우"),
                                              ("저는 하준입니다", "하준"), ("  다은!! ", "다은"), ("난 유나야", "유나") })
        {
            var got = Companion.ExtractName(input);
            Check($"ExtractName({input}) = {got}", got == want);
        }
        Check("sanitize strips emoji", Speaker.Sanitize("안녕 🦖 크앙! ♥") == "안녕  크앙!");
        Check("stage 0", Companion.StageFor(0).Level == 0);
        Check("stage 1", Companion.StageFor(30).Level == 1);
        Check("stage 3", Companion.StageFor(999).Level == 3);
        Check("dino sprite 24x24", Sprites.Dino.W == 24 && Sprites.Dino.H == 24);
        Check("dressed stage 3 has crown", Sprites.Dressed(Sprites.Dino, 3)[13, 0] == 'y');
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), lines);
        Console.WriteLine(string.Join(Environment.NewLine, lines));
        return fails == 0 ? 0 : 1;
    }
}
