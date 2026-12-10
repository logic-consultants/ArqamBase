using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ArqamBase.App.Printing;

/// <summary>One line of a printed account ledger; the brought-forward row has no amounts.</summary>
public sealed record LedgerPrintLine(DateTime? Date, string? BillNo, string? Description, string? ChequeNo, DateTime? ChequeDate,
    decimal Debit, decimal Credit, decimal Net, bool IsOk, bool IsCleared, bool IsBroughtForward);

/// <summary>An account ledger on A4 landscape: brought forward, the lines with a running balance and the OK / Chk ticks, then the totals.</summary>
public static class LedgerPrints
{
    public static IDocument Create(string accountNo, string accountName, DateTime from, DateTime to, decimal opening, decimal closing,
        IReadOnlyList<LedgerPrintLine> lines, string schoolName, SchoolPrint school) =>
        Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(10, Unit.Millimetre);
            page.DefaultTextStyle(x => x.FontFamily(PrintKit.TextFont("Times New Roman")).FontSize(9));
            // The letterhead on the first page only, so later pages hold more lines (the table heading repeats on each page).
            page.Content().Column(col =>
            {
                col.Item().PaddingBottom(6).Element(c => PrintKit.Letterhead(c, schoolName, school));
                col.Item().AlignCenter().Text("Account Ledger").FontSize(14).Bold().FontColor(PrintKit.Navy);
                col.Item().PaddingTop(4).Row(r =>
                {
                    r.RelativeItem().Text(t => { t.Span("Account: ").Bold(); t.Span($"{accountNo}  {accountName}"); });
                    r.RelativeItem().AlignRight().Text(t => { t.Span("Period: ").Bold(); t.Span($"{from:dd/MM/yyyy} to {to:dd/MM/yyyy}"); });
                });
                col.Item().PaddingTop(6).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(56);  // date
                        c.ConstantColumn(40);  // VR#
                        c.RelativeColumn();    // description
                        c.ConstantColumn(60);  // chq no.
                        c.ConstantColumn(56);  // chq date
                        c.ConstantColumn(70);  // debit
                        c.ConstantColumn(70);  // credit
                        c.ConstantColumn(84);  // balance
                        c.ConstantColumn(24);  // OK
                        c.ConstantColumn(24);  // Chk
                    });
                    table.Header(h =>
                    {
                        foreach (var (text, align) in new[] { ("Date", 0), ("VR#", 0), ("Description", 0), ("Chq no.", 0), ("Chq date", 0),
                                     ("Debit (Dr)", 2), ("Credit (Cr)", 2), ("Balance", 2), ("OK", 1), ("Chk", 1) })
                        {
                            var cell = h.Cell().Background(Colors.Grey.Lighten3).Border(0.75f).Padding(3);
                            (align == 2 ? cell.AlignRight() : align == 1 ? cell.AlignCenter() : cell).Text(text).Bold();
                        }
                    });
                    for (var i = 0; i < lines.Count; i++)
                    {
                        var l = lines[i];
                        var shade = l.IsBroughtForward ? Colors.Grey.Lighten2 : i % 2 == 0 ? Colors.Grey.Lighten4 : Colors.White;
                        IContainer Cell() => table.Cell().BorderBottom(0.25f).BorderColor(Colors.Grey.Lighten1).Background(shade).PaddingHorizontal(3).PaddingVertical(2);
                        Cell().Text(PrintKit.Date(l.Date));
                        Cell().Text(l.BillNo ?? "");
                        if (l.IsBroughtForward) Cell().Text(l.Description ?? "").Bold(); else Cell().Text(l.Description ?? "");
                        Cell().Text(l.ChequeNo ?? "");
                        Cell().Text(PrintKit.Date(l.ChequeDate));
                        Cell().AlignRight().Text(Amount(l.Debit));
                        Cell().AlignRight().Text(Amount(l.Credit));
                        if (l.IsBroughtForward) Cell().AlignRight().Text(Balance(l.Net)).Bold(); else Cell().AlignRight().Text(Balance(l.Net));
                        Cell().AlignCenter().DefaultTextStyle(s => s.FontSize(7.5f)).Text(l.IsOk ? "Yes" : "");
                        Cell().AlignCenter().DefaultTextStyle(s => s.FontSize(7.5f)).Text(l.IsCleared ? "Yes" : "");
                    }
                    var body = lines.Where(l => !l.IsBroughtForward).ToList();
                    IContainer Total(uint span = 1) => table.Cell().ColumnSpan(span).BorderTop(0.75f).BorderBottom(0.75f).PaddingHorizontal(3).PaddingVertical(3);
                    Total(5).Text($"Total · {body.Count} lines").Bold();
                    Total().AlignRight().Text(Amount(body.Sum(l => l.Debit))).Bold();
                    Total().AlignRight().Text(Amount(body.Sum(l => l.Credit))).Bold();
                    Total().AlignRight().Text(Balance(closing)).Bold();
                    Total(2).Text("");
                });
                col.Item().PaddingTop(8).Row(r =>
                {
                    r.RelativeItem().Text(t => { t.Span("Brought forward: ").Bold(); t.Span(Balance(opening)); });
                    r.RelativeItem().AlignRight().Text(t => { t.Span($"Closing balance on {to:dd/MM/yyyy}: ").Bold(); t.Span(Balance(closing)); });
                });
            });
            page.Footer().Column(f =>
            {
                f.Item().PaddingTop(30).Row(r =>
                {
                    r.RelativeItem().Element(c => PrintKit.Signature(c, "Prepared by"));
                    r.RelativeItem().AlignCenter().Element(c => PrintKit.Signature(c, "Approved by"));
                    r.RelativeItem().AlignRight().Element(c => PrintKit.Signature(c, "Checked by"));
                });
                f.Item().PaddingTop(6).Row(r =>
                {
                    r.RelativeItem().Text($"Printed {DateTime.Now:dd/MM/yyyy HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
                    r.RelativeItem().AlignRight().Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
                        t.Span("Page ");
                        t.CurrentPageNumber();
                        t.Span(" of ");
                        t.TotalPages();
                    });
                });
            });
        }));

    private static string Amount(decimal amount) => amount == 0 ? "" : amount.ToString("#,##0.##");
    private static string Balance(decimal net) => $"{Math.Abs(net):#,##0.##} {(net > 0 ? "Dr" : net < 0 ? "Cr" : "")}".Trim();
}
