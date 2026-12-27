using System.Runtime.InteropServices;

// 自分のプロセスだけに、キーを押した・離したイベントを流す（tools/mac-key-check と同じ方法）
static class Ns
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    [StructLayout(LayoutKind.Sequential)] private struct Point { public double X, Y; }
    [DllImport(Lib)] private static extern nint objc_getClass(string name);
    [DllImport(Lib)] private static extern nint sel_registerName(string name);
    [DllImport(Lib)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(Lib)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Send(nint self, nint sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Text(nint self, nint sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern void Post(nint self, nint sel, nint item, byte atStart);
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    private static extern nint Make(nint self, nint sel, nuint type, Point at, nuint flags, double time, nint window, nint context, nint chars, nint bare, byte repeat, ushort code);
    private static nint app, number;
    public static void Prepare()
    {
        app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        number = Send(Send(Send(app, sel_registerName("windows")), sel_registerName("firstObject")), sel_registerName("windowNumber"));
    }
    public static void Press(double time)
    {
        nint pool = objc_autoreleasePoolPush();
        nint text = Text(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), "f");
        for (nuint type = 10; type <= 11; type++)
            Post(app, sel_registerName("postEvent:atStart:"), Make(objc_getClass("NSEvent"), sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
                type, default, 0, time, number, 0, text, text, 0, 3), 0);
        objc_autoreleasePoolPop(pool);
    }
}
