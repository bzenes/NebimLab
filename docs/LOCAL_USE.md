# NebimLab yerel kullanım rehberi

## Başlatma ve ilk giriş

1. Windows'ta .NET 10 SDK ve yerel SQL Server Express'i hazır bulundurun. `src/NebimLab.Api/appsettings.Development.json` dosyasındaki `ConnectionStrings:DefaultConnection` değerini Windows kimlik doğrulamasıyla yerel NebimLab veritabanınıza yönlendirin. Boş kurulumda doğru SQL Server örneğini ve veritabanı adını doğruladıktan sonra EF Core migration'larını uygulayın. Mevcut bir veritabanı kullanılacaksa önce yedeğini ve migration geçmişini kontrol edin.
2. İlk yönetici hesabı henüz yoksa PowerShell'de `$env:LocalPanel__AllowSetup = 'true'` çalıştırın. Çözüm kökünden `dotnet run --project src/NebimLab.Api --launch-profile http` komutuyla API'yi başlatın. Visual Studio'da `NebimLab.Api` projesini **Başlangıç Projesi Olarak Ayarla**, `http` profilini seçin ve **Hata Ayıkla > Hata Ayıklamadan Başlat** (`Ctrl+F5`) komutunu kullanın. İlk kurulum ayarının uygulamayı başlatan süreçte tanımlı olması gerekir.
3. [Yerel paneli](http://127.0.0.1:5209/panel/) açın. İlk kullanımda bir kullanıcı adı ve en az 12 karakterli parola belirleyin. Hesap oluşturulduğunda kurulum otomatik kapanır. Sonraki açılışlarda kullanıcı adı ve parolayla giriş yapın. Uygulamanın veritabanına erişimini [hazır olma adresinden](http://127.0.0.1:5209/health/ready) kontrol edin.

Boş veritabanında şemayı hazırlamak için çözüm kökünde aşağıdaki komutu çalıştırın. `dotnet ef` kullanılamıyorsa önce `dotnet tool install --global dotnet-ef --version 10.0.15` komutuyla aracı kurun. Migration komutu, Development bağlantısında yapılandırılan hedefte şema değişikliği yapar.

```powershell
dotnet ef database update --project src/NebimLab.Api --startup-project src/NebimLab.Api -- --environment Development
```

## Katalogdan siparişe

1. `Admin` ile **Yeni kategori** açın ve kategoriyi kaydedin. **Yeni ürün** formunda benzersiz bir barkod, fiyat, başlangıç stoğu ve kategori girin. Kategoriyi seçerek listeyi filtreleyin.
2. Ürün satırındaki **Stok** düğmesinden miktarı girip hareketi kaydedin. Hareket geçmişinde miktarı ve yeni bakiyeyi kontrol edin. `Admin` ve `Warehouse` stok hareketlerini yönetebilir.
3. [Siparişler](http://127.0.0.1:5209/panel/orders.html) ekranında **Yeni sipariş** açın, ürün ve miktar seçip stoğu rezerve edin. `Admin` ve `Sales` yeni rezervasyon oluşturabilir ve aktif rezervasyonu iptal edebilir. İptal, ayrılan miktarı kullanılabilir stoğa geri ekler.
4. Ayrı bir rezervasyonu açıp **Siparişi tamamla** işlemini onaylayın. `Admin` ve `Warehouse` bu işlemi yapabilir. Kullanılabilir stok rezervasyon sırasında düşmüştür ve tamamlamada ikinci kez düşmez.
5. Üst menüde **Çıkış yap** ile oturumu kapatın. `ReadOnly` rolü ürün ve kategorileri görüntüleyebilir.

## Yönetim ve raporlar

**Admin** hesabıyla [Yönetim](http://127.0.0.1:5209/panel/admin.html) ekranını açın. Yönetim işlemleri yerel panel oturumu gerektirir. Yeni sürümle birlikte önceki çerezler geçersizleşir. Gerekirse tekrar giriş yapın.

- **Genel bakış** stokları ve sipariş durumlarını gösterir. **Yenile** ile güncel veriyi alın. **Stok listesi · Excel** en fazla 50.000 aktif ürünü XLSX olarak indirir. **Özet · PDF / Yazdır** ile açılan pencerede hedef olarak **PDF olarak kaydet** seçin.
- **Kategoriler** bölümünde adı düzenleyin veya kullanılmayan kategoriyi silin. Aktif ve arşivlenmiş ürün bağlantıları silmeyi engeller.
- **Kullanıcılar** bölümünde hesap ekleyin, rolü değiştirin, yeni parola belirleyin veya hesabı silin. Parola 12–128 karakterdir. Düzenlemede boş bırakılırsa değişmez. Kendi hesabınızı bu ekrandan değiştiremez veya silemezsiniz. Değiştirilen hesap yeniden giriş yapmalıdır.
- **İzleme** sürecin HTTP toplamlarını, son 500 isteğin p95 süresini, son 25 isteği, uygulama uyarılarını ve mesajlaşma sayaçlarını gösterir. DLQ örneği yoksa sayı gösterilmez. Sayaç ve olay geçmişi süreç yeniden başlarken sıfırlanır.
- **Nebim V3** bölümünde örnek varyant dosyasını indirin. Dosyayı seçip aktarımı onaylamak, bağlı olduğunuz yerel veritabanına ürün ekler. Dosya başına en fazla 100 varyant ve 256 KB kabul edilir. Her satırda ürün kodu, açıklama, barkod ve satış fiyatı bulunur. Renk ve beden isteğe bağlıdır. Aktif barkodlar atlanır. Aynı dosyada yinelenen varyantlar veya barkodlar reddedilir.
- **Ürün kataloğu → Düzenle → Arşivle** ile ürünün stok geçmişini koruyarak aktif listeden kaldırabilirsiniz. Aktif rezervasyon varsa önce iptal veya tamamlama gerekir.
