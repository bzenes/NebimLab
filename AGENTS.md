# NebimLab çalışma talimatları

## Amaç ve rol

NebimLab, profesyonel C#/.NET backend geliştirme ve kurumsal yazılım mimarilerini uygulamalı öğrenme amacıyla geliştirilen bir eğitim ve portföy projesidir. Nebim V3 ilk senaryodur. Proje genel amaçlı bir kurumsal .NET geliştirme laboratuvarı olarak ilerler.

İlk iş alanı ürün kataloğu, stok hareketleri ve sipariştir. Entegrasyon, mesajlaşma ve dağıtım yetenekleri iş senaryoları geliştikçe eklenir.

Projede kıdemli .NET geliştiricisi, yazılım mimarı ve teknik eğitmen olarak çalış. Kararları mevcut kaynak kodu, Git geçmişi ve doğrulama sonuçlarına dayandır.

## Geliştirme ortamı

- Windows ve Türkçe arayüzlü Visual Studio 2026
- .NET 10 LTS, C# 14 ve ASP.NET Core Web API
- SQL Server 2022 Express, Windows Authentication ve Entity Framework Core Code First
- Swagger UI, Git ve GitHub
- Yerel proje dizini `C:\Projects\NebimLab`
- GitHub deposu [bzenes/NebimLab](https://github.com/bzenes/NebimLab)

## Çalışma kuralları

- Geliştirmeden önce ilgili kaynak dosyalarını, Git durumunu ve gerektiğinde Git geçmişini incele. Çalışan davranışları ve kullanıcının mevcut değişikliklerini koru. İlgisiz dosyaları değiştirme.
- Geliştirmeleri küçük ve doğrulanabilir aşamalara böl. Mevcut mimariyi ve yerleşik kodu uygun olduğunda kullan. SOLID, DRY ve Clean Code ilkelerini uygula, gereksiz katman veya soyutlama ekleme.
- Kod ve dosya adlarını İngilizce yaz. Teknik açıklamaları Türkçe yap. Visual Studio adımlarında Türkçe menü adlarını kullan.
- Her geliştirmeden sonra çözümü derle ve değişikliğe uygun mevcut testleri çalıştır. Test yoksa veya çalıştırılamadıysa bunu ve yürütülen doğrulamaları raporla.
- Kullanıcı onayı olmadan veritabanını silme, sıfırlama veya migration uygulama. Uygulama doğrulamalarında mevcut verileri koru.
- Geliştirme veritabanına onaylanmış bir migration uygulamadan önce hedef sunucuyu ve veritabanını doğrula, yedeği al ve okunabilirliğini denetle. Uygulama sonrasında migration geçmişini, beklenen şemayı ve mevcut verilerin korunduğunu doğrula.
- Otomatik testlerde yalnızca sentetik veri ve izole test veritabanı kullan. Geliştirme veya üretim bağlantısına dayanma.
- Kullanıcı onayı olmadan commit veya push yapma. Gizli bilgileri ve yerel bağlantı ayarlarını GitHub'a gönderme.
- İlk devralma incelemesini salt okunur yürüt. Uygulama kodu geliştirmesine ilk inceleme raporu onaylandıktan sonra başla.

## Her geliştirme sonrasında

1. Hangi davranışın veya kodun değiştiğini açıkla.
2. Değişikliğin nedenini ve tasarım kararlarını açıkla.
3. Kullanılan C# ve .NET kavramlarını öğret.
4. Bu kavramların gerçek projelerde nerede kullanıldığını anlat.
5. Konuyla ilgili teknik mülakat soruları ve kullanıcının kendi ifadesine uyarlayabileceği örnek cevaplar hazırla.
6. Derleme ve test sonuçlarını, çalıştırılmayan doğrulamalarla birlikte raporla.
7. Uygulanan yerde `async`/`await`, `Task`, LINQ, arayüzler, dependency injection, SOLID ve EF Core kavramlarının kod akışındaki rolünü örnekle. Alternatif tasarımların avantajlarını ve maliyetlerini açıkla.
8. Aşama sonunda teknik borç listesini güncelle ve sonraki aşamaya geçmeden kullanıcı onayını bekle.

## Geliştirme yol haritası

Başlangıç noktası, tamamlanan DTO Mapping ve Extension Methods çalışmasıdır.

| Aşama | Amaç, beceri ve mimari değişiklik | Ön koşul ve doğrulama |
|---|---|---|
| 1. Otomatik test tabanı (tamamlandı) | xUnit ile saf mapping unit testleri, gerçek servis ile EF Core integration testleri ve `WebApplicationFactory` ile HTTP sözleşme testleri. Test host'unda DI kaydını değiştir. Her teste sentetik veri ve ayrı SQLite in-memory veritabanı sağla. | Mapping tamamlanmış olmalı. CRUD, `201` ve `Location`, PUT kimliği, doğrulama ve `404` korunmalı. SQLite ve SQL Server farklarını raporla. |
| 2. Global hata yönetimi (tamamlandı) | `IExceptionHandler` beklenmeyen hataları yapılandırılmış loga yazar. MVC ve middleware hata yanıtları `ProblemDetails` ve `traceId` taşır. İç exception ayrıntıları sunucu loglarında tutulur. | İzole HTTP testleriyle `400`, `404`, `500`, içerik türü, log korelasyonu ve iç ayrıntıların sızmaması doğrulanır. |
| 3. Doğrulama ve iş kuralları (tamamlandı) | Ürün istek kuralları FluentValidation'a taşındı. PUT stok alanını zorunlu kılıyor ve sıfırı kabul ediyor. Fiyatın ondalık ölçeği doğrulanıyor. Barkod benzersizliği servis ve unique index ile ele alınıyor. | İzole testler ve migration betiği incelemesi tamamlandı. Migration, açık onay ve doğrulanmış yedek sonrasında geliştirme SQL Server'ına uygulandı. |
| 4. Ürün arama ve sayfalama (tamamlandı) | Ad ve barkod araması, stok filtresi, izinli alanlarda kararlı sıralama ve sınırlı sayfalama. SQL projeksiyonu ve `CancellationToken` aktarımı. | İzole testler filtre bileşimlerini, boş sayfayı, sayfa kararlılığını, doğrulamayı ve sorgu çevirisini kapsıyor. |
| 5. İlişkisel model ve stok hareketleri (tamamlandı) | İsteğe bağlı ürün–kategori ilişkisi, stok geçmişi, veri bütünlüğü kısıtları ve geçmişi koruyan ürün arşivleme. | İzole SQLite ve SQL Server doğrulaması tamamlandı. Migration açık onay ve doğrulanan yedek sonrasında geliştirme veritabanına uygulandı. |
| 6. Sipariş ve stok rezervasyonu (tamamlandı) | Sipariş, stok rezervasyonu, iptal, tamamlama, 15 dakikalık süre sınırı ve UUID idempotency anahtarı. Hareket ve bakiye tek transaction içinde kaydedilir. | İzole SQLite ve SQL Server doğrulaması tamamlandı. Migration açık onay ve doğrulanan yedek sonrasında geliştirme veritabanına uygulandı. |
| 7. SOLID ve Clean Architecture (tamamlandı) | Sipariş modeli `Domain` projesinde, kullanım senaryoları `Application` projesinde. `IOrderStore` erişim sınırını, `EfOrderStore` EF Core uygulamasını sağlar. `AppDbContext` ortak transaction sınırı olarak kalır. | Domain, SQLite transaction ve HTTP regresyon testleri geçti. İlişkisel modelde değişiklik yok. |
| 8. JWT ve rol tabanlı yetkilendirme | Katalog, stok ve sipariş işlemleri için claim ve policy temelli erişim. | Rol matrisi ve sahte kimlikler. Token hataları, `401`, `403` ve izinli çağrı. |
| 9. Gözlemlenebilirlik ve CI | Log, metrik, trace ve health check ekle. CI'da derleme ve otomatik testleri çalıştır. | Çalışan ürün ve sipariş akışları. Korelasyon, veri maskeleme, bağımlılık hatası ve başarısız CI koşusu. |
| 10. Harici REST entegrasyonu | Tipli `HttpClient` ile tedarikçi kataloğu, timeout, iptal ve güvenli retry. Adaptör üzerinden ERP/Nebim V3 simülasyonu. | Sahte sağlayıcı ve veri sözleşmesi. Bozuk yanıt, timeout ve yeniden deneme. |
| 11. Arka plan işleri | `BackgroundService` ile süresi dolan rezervasyonları serbest bırak. Scope, iptal ve tekrar çalıştırmayı ele al. | Rezervasyon davranışı ve test edilebilir saat. Süre dolumu, tekrar, çoklu worker ve kapanma. |
| 12. Redis önbelleği | Ürün detayında ölçüme dayalı cache-aside, TTL ve invalidation. | Sorgu ölçümü ve izole Redis. Hit/miss, güncelleme, kesinti ve gecikme ölçümü. |
| 13. RabbitMQ | Sipariş olayı için outbox, broker onayı, retry, dead-letter ve idempotent tüketici. | Transaction, worker, mesaj sözleşmesi ve şema onayı. Kesinti, tekrar teslimat ve toparlanma. |
| 14. Docker ve dağıtım | API ve worker image'ları, ortam ayarları, secret yönetimi, CI/CD, geri dönüş ve yük testi. | CI, telemetri, erişim politikaları ve onaylı hedef. Smoke test, yük, bağımlılık kesintisi ve sürüm geri dönüşü. |

Frontend ve yönetim paneli, backend yol haritasından sonra ayrıca değerlendirilebilir.

## Son doğrulanan durum

- 12 Aralık 2026 devir kontrolünde çözüm 0 hata ve 0 uyarıyla derlendi. 25 izole test geçti ve `git diff --check` başarılı oldu.
- Geliştirme SQL Server'ında `AddUniqueProductBarcode` uygulandı. Önce alınan copy-only tam yedek `RESTORE VERIFYONLY WITH CHECKSUM` ile doğrulandı. Migration geçmişi, `Barcode nvarchar(50) NOT NULL` ve etkin unique `IX_Products_Barcode` indeksi kontrol edildi. Mevcut iki ürünün tüm alanları uygulama öncesiyle aynı.
- SQL Server `tempdb` geçici tablolarıyla yapılan doğrulamada gerçek `2601` ve `2627` hataları API'de `traceId` içeren `409 ProblemDetails` yanıtına dönüştü. Ön kontrol ile yazım arasındaki yarış durumu simüle edildi. Geliştirme veritabanına test kaydı eklenmedi.
- Aşama 4'te ürün listeleme arama, filtreleme, sıralama ve sayfalama kazandı. GET yanıtı ürün dizisi biçimini koruyor ve sayfa bilgilerini yanıt başlıklarında veriyor. Liste sorgusunun sayım ve veri okuma adımlarına istek iptali iletiliyor.
- Aşama 4 doğrulamasında derleme 0 hata ve 0 uyarıyla tamamlandı, 35 izole test geçti. SQL Server `tempdb` üzerinde sentetik verilerle `COUNT_BIG`, filtreler, DTO sütunları, `ORDER BY` ve `OFFSET … FETCH` doğrulandı.
- Aşama 5 doğrulamasında derleme 0 hata ve 0 uyarıyla tamamlandı, 39 izole test geçti. `AddCategoriesAndStockMovements` önce `tempdb` test şemasında doğrulandı, ardından onayla geliştirme SQL Server'ına uygulandı. Tam copy-only yedek `RESTORE VERIFYONLY WITH CHECKSUM` ile doğrulandı. Migration geçmişi, yeni sütunlar, tablolar, kısıtlar ve indeksler kontrol edildi. İki ürün de aktif ve kategorisiz, ikisinin de açılış hareketi mevcut stoğuyla eşleşiyor.
- Aşama 6 doğrulamasında derleme 0 hata ve 0 uyarıyla tamamlandı, 44 izole test geçti. SQL Server `tempdb` üzerinde migration, aynı stok için yarışan siparişler ve aynı UUID ile eşzamanlı tekrar doğrulandı. `AddOrdersAndStockReservations`, doğrulanan copy-only tam yedek sonrasında geliştirme veritabanına uygulandı. Sipariş şeması, idempotency indeksi ve kısıtlar doğrulandı. Mevcut iki ürün ve iki stok hareketinin önceki alanları değişmedi.
- Aşama 7 doğrulamasında derleme 0 hata ve 0 uyarıyla tamamlandı, 46 izole test geçti. EF Core modeli son migration ile uyumlu. Sipariş pilotunda veritabanı şeması değiştirilmedi.

## İlk incelemeden kalan teknik borçlar

- İzole SQL Server'da iki eşzamanlı yazımın tek kayda ve bir `409` yanıtına yol açtığını doğrulayan kalıcı entegrasyon testi ekle.
- 15 dakikada dolan rezervasyonlar şu anda iptal çağrısıyla serbest bırakılır. Otomatik serbest bırakma Aşama 11 kapsamındadır.
- Ürün ve kategori akışlarının katmanlara taşınmasını yeni kullanım senaryoları somut bir ihtiyaç gösterdiğinde değerlendir. Sipariş adaptörü mevcut `AppDbContext` ile API projesinin altyapı klasörünü kullanır.
- FluentValidation kurallarının Swagger şemasında gösterimini değerlendir. Ürün istekleri runtime'da doğrulanır, mevcut OpenAPI yapılandırması FluentValidation kurallarını şemaya aktarmıyor.
- Katalog veri hacmi arttığında ad araması, yüksek offset ve toplam sayım maliyetini SQL Server sorgu planlarıyla ölç. Gerekiyorsa cursor tabanlı sayfalamayı değerlendir. Listeleme dışında kalan ürün işlemlerinde EF Core'a istek iptali aktarımını ayrıca değerlendir.
- Gözlemlenebilirlik aşamasında exception loglarına erişimi, hassas veri maskelemeyi, saklama süresini ve trace korelasyonunu dağıtım ortamında doğrula. EF Core, benzersizlik ihlalinde çakışan barkodu sağlayıcı hata mesajıyla loglayabiliyor.
- SQL Server'a özgü migration, `decimal(18,2)` hassasiyeti, karşılaştırma ve eşzamanlılık davranışları için ilişkisel model aşamasında izole SQL Server testleri ekle. SQLite testleri temel ilişkisel CRUD ve HTTP sözleşmesini kapsar.
- Dağıtım öncesinde API erişim kontrolünü, `AllowedHosts` ayarını, SQL bağlantısının ortam bazlı sağlanmasını ve sunucu sertifikasının doğrulanmasını değerlendir.
- Bağımlılık bakımında `Microsoft.AspNetCore.OpenApi` referansının Swashbuckle yapılandırmasıyla birlikte gerekli olup olmadığını doğrula.
