using DeYas.Contracts.Authorization;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Encodings.Web;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public sealed class PanelChecks(IDataProtectionProvider keys)
{
    public static string Version => $"panel-{typeof(PanelChecks).Assembly.ManifestModule.ModuleVersionId:N}";
    public static readonly (string Id,string Title,string Detail)[] Catalog = [
        ("A01","Erişim kontrolü","İzleyici alarm kapatamaz. Operatör kapatabilir, eşik değiştiremez."),
        ("A02","Güvenlik yapılandırması","Panelin yönetim ağına erişim kısıtlarını doğrulayın."),
        ("A03","Yazılım tedarik zinciri","Doğrudan derleme referansları sayılır. Paket taraması ayrıca gerekir."),
        ("A04","Şifreleme","Panelin veri koruma servisi örnek metni korur ve geri okur."),
        ("A05","Enjeksiyon","HTML metninde özel karakterler kodlanır. SQL sorguları kapsam dışıdır."),
        ("A06","Güvenli tasarım","Kritik bulgu tekrar test kaydı olmadan kapatılamaz."),
        ("A07","Kimlik doğrulama","Panelde kişisel giriş yok. Ağ erişimini ve servis kimliğini doğrulayın."),
        ("A08","Veri bütünlüğü","Eski kayıt kimliğiyle eş zamanlı güncelleme reddedilir."),
        ("A09","Kayıt ve uyarılar","Test geçmişinde kullanıcı, zaman ve kanıt birlikte saklanır."),
        ("A10","Hata yönetimi","Geçersiz test başlığı reddedilir ve kayıt değişmez.")
    ];

    public PanelRun Run(string selection,string actor)
    {
        var items = Catalog.Where(x=>selection=="all" || x.Id==selection).ToArray();
        if (items.Length==0 || string.IsNullOrWhiteSpace(actor)) throw new ArgumentException();
        return new(Guid.NewGuid(),Version,DateTimeOffset.UtcNow,actor,items.Select(item=>{
            try
            {
                if(item.Id is "A02" or "A07")
                    return new PanelCheck(item.Id,item.Title,"İnceleme gerekli",item.Detail);
                if(item.Id=="A03")
                {
                    var refs=typeof(PanelChecks).Assembly.GetReferencedAssemblies();
                    return new PanelCheck(item.Id,item.Title,"İnceleme gerekli",$"{refs.Length} referans. "+item.Detail);
                }
                var ok=Verify(item.Id);
                return new PanelCheck(item.Id,item.Title,ok?"Kontrol geçti":"Kontrol başarısız",item.Detail);
            }
            catch(Exception)
            {
                return new PanelCheck(item.Id,item.Title,"Çalıştırılamadı",item.Detail);
            }
        }).ToArray());
    }

    private bool Verify(string id)
    {
        switch(id)
        {
            case "A01":
                var ops=MonitoringOperations.Permissions(["operate"]);
                return !MonitoringOperations.Permissions(["view"]).Contains("alarms.close") &&
                    ops.Contains("alarms.close") && !ops.Contains("alarms.threshold");
            case "A04":
                var protector=keys.CreateProtector("PanelChecks");
                var sample=Guid.NewGuid().ToString();
                var value=protector.Protect(sample);
                return value!=sample && protector.Unprotect(value)==sample;
            case "A05": return HtmlEncoder.Default.Encode("<&>")=="&lt;&amp;&gt;";

        }
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new SecurityReviewStore(dir.FullName);
            var start=DateTimeOffset.UtcNow;
            store.Append("test",id,"Kritik","örnek","check",null);
            var first=store.Read("test").Single();
            if(id=="A09") return first.Actor=="check" && first.Utc>=start && first.Evidence=="örnek";
            try
            {
                if(id=="A10") store.Append("test","invalid","Kritik","örnek","check",null);
                else store.Append("test",id,id=="A06"?"Başarılı":"Kritik","örnek","check",id=="A06"?first.Id:null);
                return false;
            }
            catch(ArgumentException) when(id=="A10") {}
            catch(InvalidOperationException) when(id=="A06" || id=="A08") {}
            return store.Read("test").Single()==first;
        }
        finally { dir.Delete(true); }
    }
}
