using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MangaOrganizer.Server;

[SupportedOSPlatform("windows")]
internal static class WindowsLauncherDialog
{
    internal const int Close = 8;

    internal static int Show(string heading, string message, params (int Id, string Text)[] choices)
    {
        var size = Marshal.SizeOf<DialogButton>();
        var buttons = choices.Length == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(size * choices.Length);
        var allocated = 0;
        try
        {
            for (; allocated < choices.Length; allocated++)
                Marshal.StructureToPtr(new DialogButton(choices[allocated].Id, choices[allocated].Text), buttons + allocated * size, false);

            var config = new DialogConfig
            {
                Size = (uint)Marshal.SizeOf<DialogConfig>(),
                Flags = 0x8, // Allow the window to close via Escape or the title bar.
                CommonButtons = 0x20, // Close
                WindowTitle = "Yomifold Server",
                MainInstruction = heading,
                Content = message,
                ButtonCount = (uint)choices.Length,
                Buttons = buttons,
                DefaultButton = choices.Length == 0 ? Close : choices[0].Id,
            };
            if (TaskDialogIndirect(ref config, out var result, IntPtr.Zero, IntPtr.Zero) >= 0) return result;
        }
        catch (EntryPointNotFoundException) { }
        finally
        {
            for (var index = 0; index < allocated; index++) Marshal.DestroyStructure<DialogButton>(buttons + index * size);
            Marshal.FreeHGlobal(buttons);
        }

        return ShowFallback(heading + "\n\n" + message, choices);
    }

    private static int ShowFallback(string message, ReadOnlySpan<(int Id, string Text)> choices)
    {
        if (choices.Length == 0)
        {
            MessageBoxW(IntPtr.Zero, message, "Yomifold Server", 0);
            return Close;
        }
        var next = choices.Length > 2 ? "More actions" : choices.Length == 2 ? choices[1].Text : null;
        var details = next is null ? $"OK: {choices[0].Text}" : $"Yes: {choices[0].Text}\nNo: {next}";
        var fallback = MessageBoxW(IntPtr.Zero, message + "\n\n" + details, "Yomifold Server", next is null ? 1u : 3u);
        return fallback switch
        {
            1 or 6 => choices[0].Id,
            7 when choices.Length > 2 => ShowFallback(message, choices[1..]),
            7 when choices.Length == 2 => choices[1].Id,
            _ => Close,
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private readonly record struct DialogButton(int Id, string Text);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct DialogConfig
    {
        public uint Size;
        public IntPtr Parent, Instance;
        public uint Flags, CommonButtons;
        public string? WindowTitle;
        public IntPtr MainIcon;
        public string? MainInstruction, Content;
        public uint ButtonCount;
        public IntPtr Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public IntPtr RadioButtons;
        public int DefaultRadioButton;
        public string? VerificationText, ExpandedInformation, ExpandedControlText, CollapsedControlText;
        public IntPtr FooterIcon;
        public string? Footer;
        public IntPtr Callback, CallbackData;
        public uint Width;
    }

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern int TaskDialogIndirect(ref DialogConfig config, out int button, IntPtr radioButton, IntPtr verificationChecked);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
