using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using KtuDeYasPortal.Panel.Infrastructure.Persistence;
using DeYas.Contracts.Authorization;

static void Check(bool value,string label)
{
    if (!value) throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
}
static void Reject(Action action,string label)
{
    try {action();}
    catch(InvalidOperationException){Check(true,label);return;}
    throw new Exception(label);
}
var servicesFound=DockerVersions.ParseDocker("app|timeseries-consumer|worker1|repo/ts:r1|running\napp|timeseries-consumer|worker2|repo/ts:r1|running\napp|timeseries-service|api|repo/ts:r1|running\napp|inactive|a|repo/a|exited\napp|inactive|b|repo/b|paused\napp|inactive|c|repo/c|restarting\napp|inactive|d|repo/d|created\n||standalone|repo/test:r1|running");
Check(servicesFound.Length==3 && servicesFound.Select(x=>x.Key).Distinct().Count()==3,"Docker versions distinguish services, merge replicas");
Check(servicesFound.All(x=>x.Service!="inactive"),"Docker excludes stopped, paused, restarting and created containers");
Check(!MonitoringOperations.Permissions(["view","alarms"]).Contains("alarms.close"),"viewer");
Check(MonitoringOperations.Permissions(["operate"]).Contains("alarms.close") && !MonitoringOperations.Permissions(["operate"]).Contains("alarms.threshold"),"operator");
Check(MonitoringOperations.Permissions(["engineer"]).Contains("alarms.threshold"),"engineer");
Check(!MonitoringOperations.Permissions(MonitoringOperations.All).Contains("platform.admin"),"no implicit admin");
var dir=Directory.CreateTempSubdirectory();
try{
    var book = new TransferTargetStore(Path.Combine(dir.FullName, "targets"));
    var site = Guid.NewGuid();
    var first = book.Update(site, null, new(Guid.Empty, "", "pc1.local", 1883, "Alternatif")).Single();
    var both = book.Update(site, null, new(Guid.Empty, "İkinci arşiv", "100.76.134.39", 1883, "Yedek"));
    Check(first.Name == "Alternatif" && both.Length == 2 && book.Read(Guid.NewGuid()).Length == 0, "Targets isolated by structure");
    try { book.Update(site, null, first with {Host="PC1.local."}); throw new Exception("duplicate"); }
    catch (ArgumentException) { Check(true,"Duplicate address rejected"); }
    var updated = book.Update(site, first, first with {Name="Saha 1"}).Single(t => t.Id == first.Id);
    try { book.Update(site, first, null); throw new Exception("stale"); }
    catch (ArgumentException) { Check(true,"Stale target deletion rejected"); }
    book.Update(site, updated, null);
    Check(new TransferTargetStore(Path.Combine(dir.FullName, "targets")).Read(site).Single().Kind == "Yedek", "Targets persist");
    var store=new SecurityReviewStore(dir.FullName);
    var services=new ServiceCollection();
    services.AddLogging();
    services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
    services.AddSingleton<PanelChecks>();
    using var sp=services.BuildServiceProvider();
    var runner=sp.GetRequiredService<PanelChecks>();
    var run=runner.Run("all","test-admin");
    foreach(var item in run.Checks)Check(item.Status==(item.Id is "A02" or "A03" or "A07"?"İnceleme gerekli":"Kontrol geçti"),item.Id+" "+item.Status);
    Check(run.Checks.Length==10 && runner.Run("A07","test-admin").Checks.Single().Id=="A07","test selection");
    store.Tests.Save(run);
    var pdf=PanelPdf.Create(store.Tests.History().Single());
    if(Environment.GetEnvironmentVariable("SAMPLE_PDF") is {} path)File.WriteAllBytes(path,pdf);
    try{store.Tests.Attach(run,[1,2],"tester");throw new Exception("wrong PDF");}
    catch(InvalidDataException){Check(!store.Tests.Attached(run.Id),"unmatched PDF rejected");}
    store.Tests.Attach(run,pdf,"tester");
    Check(store.Tests.Attached(run.Id),"archive PDF");
    var one=runner.Run("A01","test-admin");
    using var output=new MemoryStream();
    store.Tests.ExportZip(output,run.Version,[run,one]);
    output.Position=0;
    using var zip=new System.IO.Compression.ZipArchive(output,System.IO.Compression.ZipArchiveMode.Read);
    Check(zip.Entries.Count==14 && zip.Entries.Count(x=>x.Name=="rapor.pdf")==2,"ZIP includes archived and generated reports");
    Check(run.Checks.All(c=>zip.Entries.Count(e=>e.Name==c.Id+".pdf")==1),"ZIP individual categories");
    using var copy=new MemoryStream();
    using(var entry=zip.Entries.First(e=>e.Name=="rapor.pdf").Open())entry.CopyTo(copy);
    Check(copy.ToArray().SequenceEqual(pdf),"ZIP archived PDF preserved");
    try{store.Tests.ExportZip(Stream.Null,"wrong",[run]);throw new Exception("mixed versions");}
    catch(ArgumentException){Check(true,"ZIP version isolation");}
    store.Append("v1","A01","Kritik","T-001","tester",null);
    var row=store.Read("v1").Single();
    Check(SecurityReviewStore.Blocking(row.Result),"critical gate");
    Reject(()=>store.Append("v1","A01","Başarılı","T-002","tester",row.Id),"must retest");
    Reject(()=>store.Append("v1","A01","Düşük","T-003","tester",row.Id),"no downgrade");
    Reject(()=>store.Append("v1","A01","Tekrar test başarılı","T-004","tester",null),"stale update");
    store.Append("v1","A01","Tekrar test başarılı","T-005","tester",row.Id);
    Check(new SecurityReviewStore(dir.FullName).Read("v1").Length==2 && store.Read("v2").Length==0,"history and version isolation");
} finally {dir.Delete(true);}
