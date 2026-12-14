# NebimLab v1.1

Yeni sürüm yerel yönetim panelini, katalog işlemlerini ve izole doğrulamayı genişletir. Yeni veritabanı şeması veya NuGet bağımlılığı gerektirmez. [Kullanım adımları](LOCAL_USE.md)

## Kapsam

| Alan | Uygulama | Kontrol |
|---|---|---|
| Nebim V3 simülasyonu | Örnek JSON akışındaki ürün kodu, açıklama, renk, beden, barkod ve satış fiyatı katalog girdisine dönüştürülür. | Hatalı parti hiçbir satır eklemez. Tekrar gönderilen aktif barkodlar atlanır. |
| İstek iptali | Ürün ekleme, güncelleme ve arşivlemede HTTP iptali EF Core sorgularına ve kayda iletilir. | Önceden iptal edilmiş işlemler bakiyeyi ve adı değiştirmez. |
| Ürün arşivi | Düzenleme ekranında onaylı arşivleme vardır. | Chromium akışı ve rezervasyon engeli sınanır. |
| Katman ayrımı | Ürün ve stok kuralları Domain, kategori işlemleri Application, EF adaptörü API altyapısında bulunur. | Saf iş kuralı ve ilişkisel veri testleri birlikte çalışır. |
| Swagger | Ürün, sorgu ve sipariş kısıtları OpenAPI şemasında belirtilir. | Şema çıktısındaki fiyat, barkod, stok, sayfa ve sipariş sınırları denetlenir. |
| İzleme | Yerel Admin ekranında istek, hata, gecikme, SQL outbox ve DLQ bilgileri toplanır. | Son istekler, sayaçlar ve ölçüm kaynağı kesintisi sınanır. |
| Katalog yükü | 100.000 sentetik ürün üzerinden sayım, ilk ve son sayfa, ad, barkod ve imleç maliyetleri ölçülür. | Son 20 kimlik aynı sırada dönmelidir. |
| Kategori yönetimi | Admin kategori adını değiştirebilir ve kullanılmayan kategorileri silebilir. | Aktif veya arşivli bağlantıda 409, yetkisiz rolde 403 döner. |
| Kullanıcı ve roller | Yerel hesaplar dosyada atomik olarak değiştirilir. | Hesap değişikliği ve silme önceki oturumu geçersiz kılar. |
| Gösterge paneli | Stok toplamları ve sipariş durum grafiği SQL gruplaması kullanır. | Dar ekran ve sipariş sonrası stok bakiyesi kontrol edilir. |
| Raporlar | Aktif ürünler XLSX, özet raporu tarayıcı yazdırma yoluyla PDF olarak alınır. | XLSX hücre türleri, baştaki sıfırlar, formül benzeri adlar ve Chromium PDF çıktısı doğrulanır. |
| Kapsam | Microsoft Code Coverage ile Cobertura üretilir. | API, Application ve Domain ölçülür. Test kodu, migration ve üretilen kaynaklar kapsam dışındadır. |
| Broker depolama kaybı | Eski broker durdurulur. Bağımsız dizindeki broker için eksik olaylar SQL kayıtlarından yeniden yayımlanır. | 12 olayın dördü kesinti öncesinde işlenir. Sekizi kurtarılır. İkinci tekrar sıfır yayın üretir. |

## Doğrulama sonuçları

14 Aralık 2026 yerel Release derlemesi 0 hata ve 0 uyarıyla sonuçlandı. 142 test geçti. Başarısız veya atlanan test yok. SQLite, yerel SQL Server test şemaları, Chromium, Redis ve iki ayrı RabbitMQ veri dizini kullanıldı.

| Kod | Satır kapsamı | Dal kapsamı |
|---|---:|---:|
| API | %95,86 | %82,37 |
| Application | %97,89 | %90,38 |
| Domain | %98,13 | %90,48 |
| Toplam | %96,09 (1.867 / 1.943) | %83,21 |

Kapsam .NET kodunu ölçer. JavaScript ve CSS bu oranlara dahil değildir. Chromium testi 390 piksel genişlikte stok, sipariş, hesap, arşivleme, kategori düzenleme ve rapor akışlarını da kontrol eder.

### Katalog ölçümü

| Tek yerel koşu | Süre (ms) | Oturumdaki mantıksal okuma farkı |
|---|---:|---:|
| Toplam sayım | 21,99 | 1.392 |
| İlk sayfa | 9,91 | 661 |
| 5.000. sayfa | 40,80 | 2.014 |
| Ad içinde arama | 163,80 | 1.446 |
| Barkod ön eki | 360,21 | 1.301 |
| Aynı son 20 satır, imleçle | 10,73 | 28 |

Sayfalı API toplam sayımı da yapar. İmleç sorgusu yalnızca bilinen son kimlikten sonraki satırları okur. Ölçümler tek koşuda, kapsam toplama açıkken ve oturum sayaçları üzerinden alındı. Plan maliyeti veya tekrarlı yük testi olarak yorumlanmamalıdır. Doğrudan sayfa seçimi korunmuştur. Sıralı gezinme baskın hale gelirse ayrı bir imleç seçeneği değerlendirilebilir. Bu sonuçlara dayanarak indeks eklenmedi.

İlk yüksek hacimli veri hazırlığında zaman aşımı görüldü. 1.000 satırlık partilere geçildi. Yük ölçümü diğer testlerden ayrıldı. Yayıncılar kendi doğrulanmış bağlantılarını açık tutuyor. Kesinti testinde başlatıcı kapandıktan sonra broker bağlantısının gerçekten reddedilmesi bekleniyor.

## Teknik kararlar

- Ürün, kategori ve stok modellerinin derlemesi değişti. EF Core model geçmişindeki tam adları korumak için eski ad alanları korunuyor. Domain projesi API projesine başvurmaz. Kategori kullanım senaryoları `ICategoryStore` üzerinden çalışır. DI bu arayüzü istek başına `EfCategoryStore` ile eşleştirir.
- `Task` sonucu henüz hazır olmayan çalışmayı temsil eder. Servis EF Core çağrısını `await` ile bekler. `CancellationToken` çağrı zincirinden geçirilir. Veritabanı kaydı tamamlandıktan sonra önbellek temizliği bağlantı kopsa bile denenir. İptal, tamamlanmış transaction'ı geri almaz.
- FluentValidation çalışma zamanı kurallarını uygular. Swagger filtreleri istemcilere kısıtları açıklar. Aynı ürünün siparişte tekrarı ve fiyatın sondaki sıfırları gibi koşullar açıklama metninde de yer alır.
- İzleme tek yerel süreç içindir. En yeni 25 istek ve 25 uyarı veya hata bellekte tutulur. Rota şablonu ve iz kimliği ile olaylar eşleştirilir. İstek gövdesi, sorgu dizisi, parola, oturum çerezi ve ham exception içeriği panele taşınmaz.
- Nebim V3 örneği projeye özgü sentetik bir sözleşmedir. Gerçek servis adresi, sağlayıcı kimlik bilgileri veya resmî sözleşme gerektirmez. Dosya içindeki ürün kodu, renk ve beden birlikte benzersiz olmalıdır. Kalıcı eşleştirme aktif barkod üzerinden yapılır.
- Broker kurtarma testi eski diski yeniden kullanmaz. SQL outbox ve tüketici kayıtlarının sağlam kaldığı varsayılır. Yönetici tarafından kayıp olduğu belirlenen en fazla 500 olay kimliği için yalnızca yayınlanmış ama tüketilmemiş satırlar seçilir. Tekrar teslim ihtimali tüketicide olay kimliğiyle karşılanır. Fiziksel disk silme, yedekten broker dosyalarını geri yükleme ve SQL ile brokerın birlikte kaybı bu testte yoktur.

## Tekrar çalıştırma

Windows üzerinde PowerShell 7.4+, .NET 10 SDK, yerel SQL Server, Node.js, Chromium, Redis, Erlang ve RabbitMQ gerekir. Yerel SQL Server oturumu Windows kimliğiyle paylaşımlı bellek üzerinden yalnızca `tempdb` hedefini kabul eder. Her geçici şema sahiplik kaydıyla denetlenir. SQLite yalnızca bellekte kullanılır.

```powershell
dotnet restore NebimLab.sln
npm ci --prefix tools/panel-smoke
./tools/verification/Verify-Release.ps1 -RabbitHome $rabbitHome -ErlangHome $erlangHome -RedisServer $redisExe -Browser $chromeExe
```

Değişkenler sırasıyla RabbitMQ ve Erlang kurulum klasörlerini, Redis sunucusu ve Chromium çalıştırılabilir dosyalarını gösterir. Betik kendi geçici dizininde iki RabbitMQ düğümü ve bir Redis süreci açar. Test bitiminde sadece kendi süreçlerini durdurur. Başta yazdırılan dizinde TRX, Cobertura XML ve servis günlükleri kalır. GitHub iş akışında yerel SQL Server ve kesinti senaryosu çalışmaz.

## Teknik görüşme için örnekler

- **Neden kategori silmeden önce sadece listeyi kontrol etmek yetmez?** Eşzamanlı bir kayıt kontrol sonrası kategoriye bağlanabilir. Silme koşulunu tek SQL komutunda uygular ve yabancı anahtarı korurum.
- **Yayın onayı mesajın işlendiğini kanıtlar mı?** Brokerın kabulünü gösterir. Tüketici kaydı oluşana kadar outbox satırını korur, kayıpta özgün kimlikle yeniden yayımlarım.
- **Yüksek sayfalarda imleç neden avantajlı olabilir?** Sıralı anahtardaki son değerden ilerler. Rastgele sayfaya atlama ve kesin toplam sayısı gerekiyorsa bu ihtiyaçları ayrıca ele alırım.
