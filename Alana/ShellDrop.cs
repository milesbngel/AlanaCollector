using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Alana;

internal static class ShellDrop
{
    public static void ReportNoSourceDeletion(System.Windows.IDataObject data)
    {
        if (data is not IDataObject native)
            return;

        uint clipboardFormat = RegisterClipboardFormat("Performed DropEffect");
        if (clipboardFormat == 0)
            return;

        nint buffer = GlobalAlloc(0x0002, sizeof(int)); // GMEM_MOVEABLE for TYMED_HGLOBAL.
        if (buffer == 0)
            return;

        try
        {
            nint address = GlobalLock(buffer);
            if (address == 0)
                return;
            Marshal.WriteInt32(address, 0); // The receiver owns the entire move.
            GlobalUnlock(buffer);

            var format = new FORMATETC
            {
                cfFormat = unchecked((short)clipboardFormat),
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = TYMED.TYMED_HGLOBAL
            };
            var medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = buffer };
            native.SetData(ref format, ref medium, release: true);
            buffer = 0; // Ownership was transferred to the data object.
        }
        catch (Exception ex) when (ex is COMException or NotImplementedException or NotSupportedException)
        {
            // The drop effect also signals that the drag source should leave its files alone.
        }
        finally
        {
            if (buffer != 0)
                GlobalFree(buffer);
        }
    }

    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormat(string format);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalFree(nint memory);
}
