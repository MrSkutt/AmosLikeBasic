namespace AmosLikeBasic;

// The mouse over the game picture, in the game's own pixels, for AMOS mode's Mouse Key, X Mouse and
// AMAL. The game window (MainWindow, GamePlayer) keeps it up to date.
public static class GameMouse
{
    public static volatile int X, Y;
    public static volatile int Buttons;      // bit 0 the left button, bit 1 the right one
    private static int _clicks;

    public static void Press(int button)
    {
        Buttons |= button;
        System.Threading.Interlocked.Or(ref _clicks, button);
    }

    public static void Release(int button) => Buttons &= ~button;

    // The buttons pressed since the last time it was asked (Mouse Click)
    public static int TakeClicks() => System.Threading.Interlocked.Exchange(ref _clicks, 0);

    public static void Reset() { Buttons = 0; _clicks = 0; }
}
