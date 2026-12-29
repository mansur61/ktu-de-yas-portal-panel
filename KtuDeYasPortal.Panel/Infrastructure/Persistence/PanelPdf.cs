using System.Text;
using System.Globalization;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public static class PanelPdf
{
    // One A4 page. Reserve six WinAnsi slots for the Turkish letters.
    private static string Hex(string text) => Convert.ToHexString(Encoding.Latin1.GetBytes(
        text.Replace('Ğ','Ð').Replace('ğ','ð').Replace('İ','Ý').Replace('ı','ý').Replace('Ş','Þ').Replace('ş','þ')));
    public static byte[] Create(PanelRun run)
    {
        var stream=new StringBuilder();
        void Text(int x,int y,int size,string text,string color="0.08 0.19 0.25") =>
            stream.Append(FormattableString.Invariant($"BT /F {size} Tf {color} rg {x} {y} Td <{Hex(text)}> Tj ET\n"));
        Text(36,797,12,"DSİ   /   DE-YAS     ·     YÖNETİM PANELİ","0 0.4 0.35");
        Text(36,764,21,"OWASP Top 10 · 2025   /   Ön kontrol raporu");
        Text(36,737,10,run.Version+"    ·    "+run.Utc.ToString("u",CultureInfo.InvariantCulture)+" UTC");
        Text(36,716,9,"Test "+run.Id.ToString("N")+"    /    Kullanıcı "+run.Actor[..Math.Min(42,run.Actor.Length)]);
        var y=678;
        foreach(var check in run.Checks)
        {
            Text(36,y,12,check.Id+"   "+check.Title);
            Text(400,y,11,check.Status,check.Status=="Kontrol geçti"?"0 0.4 0.32":"0.65 0.22 0.05");
            Text(36,y-18,10,"Kapsam   "+check.Detail);
            y-=55;
        }
        Text(36,102,11,"Kapsam yalnızca çalışan panelin yukarıda belirtilen kontrolleridir.");
        Text(36,82,10,"Saha ve merkez servisleri, bağımlılık açıkları ve harici bulgular ayrıca değerlendirilir.");
        Text(36,62,10,"Bu rapor sızma testi veya kabul onayı yerine geçmez.");
        string[] objects=[
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /Type /Encoding /BaseEncoding /WinAnsiEncoding /Differences [208 /Gbreve 221 /Idotaccent /Scedilla 240 /gbreve 253 /dotlessi /scedilla] >> >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}endstream"];
        var pdf=new StringBuilder("%PDF-1.4\n");
        var index=new StringBuilder("xref\n0 6\n0000000000 65535 f \n");
        for(int i=0;i<objects.Length;i++){
            index.Append(pdf.Length.ToString("D10",CultureInfo.InvariantCulture)+" 00000 n \n");
            pdf.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var offset=pdf.Length;
        pdf.Append(index).Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
