using StandbyLens;
internal static partial class Tests
{
    private static void RunCore()
    {
        var case1 = Examples.Load(Mode.Resume);
        CheckThat(case1.Key?.Kind == Kind.Wake && case1.Key.At < case1.Key.Logged, "embedded wake time precedes logging");
        var case2 = Examples.Load(Mode.Standby);
        CheckThat(case2.Key?.Kind == Kind.Update && case2.Sessions.Length == 1, "bracketed activity");
        CheckThat(Examples.Load(Mode.Unavailable).Finding == Finding.Inconclusive, "denied event log");
    }
}
