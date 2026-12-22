// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.Workbench.Clipboard;

/// <summary>The clipboard's own form of HTML: before the page stands where its parts are, in bytes.</summary>
public static class HtmlFormat
{
    public const string Name = "HTML Format";
    private const string Before = "<html><body><!--StartFragment-->", After = "<!--EndFragment--></body></html>";

    public static byte[] Wrap(string fragment)
    {
        // The numbers have a set width, so the header is as long whatever they are.
        var page = Header(0, 0, 0, 0).Length;
        var start = page + Before.Length;
        var end = start + Encoding.UTF8.GetByteCount(fragment);
        return Encoding.UTF8.GetBytes(string.Concat(Header(page, end + After.Length, start, end), Before, fragment, After));
    }

    private static string Header(int page, int pageEnd, int fragment, int fragmentEnd) =>
        $"Version:0.9\r\nStartHTML:{page:D10}\r\nEndHTML:{pageEnd:D10}\r\nStartFragment:{fragment:D10}\r\nEndFragment:{fragmentEnd:D10}\r\n";
}
