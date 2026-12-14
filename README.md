# NebimLab

NebimLab, ürün kataloğu, stok hareketleri, sipariş ve stok rezervasyonunu yöneten bir .NET 10 Web API uygulamasıdır. REST üzerinden tedarikçi kataloğu aktarımı yapar. Yönetim panelinde Nebim V3 için örnek bir ürün varyantı aktarımını simüle eder.

Uygulama yerel bilgisayarda çalıştırılır. GitHub Actions kaynak kodun derleme ve test doğrulamasını yapar.

[v1.1 değişiklikleri ve doğrulama raporu](docs/RELEASE_1_1.md) · [Yerel kullanım](docs/LOCAL_USE.md)

## Proje yapısı

- `src/NebimLab.Api` — ASP.NET Core Web API ve EF Core altyapısı. Ürün akışı `IProductService` üzerinden çalışır. Sipariş altyapısı `EfOrderStore` üzerinden mevcut `AppDbContext` ve migration geçmişini kullanır.
- `src/NebimLab.Application` — Kategori yönetimi, sipariş oluşturma, idempotency ve stok rezervasyonu kullanım senaryoları. Veri erişimi için sipariş akışına özgü `IOrderStore` arayüzünü tanımlar.
- `src/NebimLab.Domain` — Ürün, kategori, stok hareketi ve sipariş modeli, durum geçişleri ve rezervasyonun tamamlanma süresi. HTTP ve EF Core bağımlılığı yoktur.
- `tests/NebimLab.Api.Tests` — xUnit domain ve mapping birim testleri, EF Core ve HTTP entegrasyon testleri. Veritabanı testleri sentetik veri ve bellek içi SQLite veya sahipliği doğrulanmış yerel SQL Server test şeması kullanır.

## Yerel geliştirme

[Yerel kurulum ve kullanım rehberi](docs/LOCAL_USE.md), ilk açılıştan sipariş tamamlamaya kadar panel adımlarını gösterir.

SDK hedefi .NET 10'dur. Windows üzerinde yerel SQL Server geliştirme bağlantısını Git kapsamı dışındaki `src/NebimLab.Api/appsettings.Development.json` dosyasında `ConnectionStrings:DefaultConnection` anahtarıyla yapılandırın. Gerçek bağlantı bilgilerini depoya eklemeyin.

```powershell
dotnet build NebimLab.sln
dotnet test NebimLab.sln
dotnet run --project src/NebimLab.Api --launch-profile http
```

Visual Studio'da `NebimLab.Api` başlangıç projesini ve `http` başlatma profilini seçebilirsiniz. Swagger UI Development ortamında [localhost:5209/swagger](http://localhost:5209/swagger) adresindedir. Ürün CRUD ve hata yanıtı örnekleri [NebimLab.Api.http](src/NebimLab.Api/NebimLab.Api.http) dosyasındadır. Örnek yazma isteklerini yetkilendirilmiş bir test veritabanında çalıştırın.

[Yerel ürün paneli](http://127.0.0.1:5209/panel/) kullanıcı adı ve parolayla açılır. Panel ürün adı ve barkod araması, stok filtresi, sıralama ve sayfalama sunar. Oturumu kapatmak için üst bölümdeki **Çıkış yap** düğmesini kullanın.

Panelde ürün ekleme ve düzenleme, `Admin` rolüne açıktır. Düzenleme formu ürünü API'den yeniden okur. Yerel fiyat girişinde ondalık ayırıcı olarak virgül veya nokta kullanılabilir. API doğrulama hataları formda gösterilir.

İlk yönetici hesabı için kurulum modu açık olmalıdır. Uygulamayı ilk kez kendiniz başlatıyorsanız PowerShell'de `$env:LocalPanel__AllowSetup = 'true'` ayarını yapın, API'yi başlatın ve panelde kullanıcı adı ile en az 12 karakterli bir parola belirleyin. İlk hesap oluşturulunca kurulum kapanır. Hesabın parola özeti yerel kullanıcı profilindeki `NebimLab/panel-accounts.json` dosyasında tutulur. Sonraki çalıştırmalarda kurulum ayarı gerekmez.

### Paneli Chromium ile doğrulama

Node.js 24 ile çözüm kökünden aşağıdaki komutları çalıştırın. Test ayrı bir loopback Kestrel sunucusu, boş SQLite veritabanı ve geçici hesap dosyası açar. GitHub Actions bu testi çalıştırır. Yerelde `NebimLab_TestBrowserScript` tanımlıysa `dotnet test` tarayıcı senaryosunu da çalıştırır.

```powershell
npm ci --prefix tools/panel-smoke
npm run install:chromium --prefix tools/panel-smoke
$env:NebimLab_TestBrowserScript = (Resolve-Path tools/panel-smoke/panel-workflow.cjs).Path
dotnet test NebimLab.sln -c Release --filter FullyQualifiedName~ChromiumCompletesTheLocalPanelWorkflow
```

### SQL Server eşzamanlılık testleri

Test, iki sipariş isteği aynı stok sürümünü okuduktan sonra ikisinin de yazmasını sağlar. Farklı anahtarlarda `201` ve `409`, aynı `Idempotency-Key` ile `201` ve `200` bekler. İki durumda da tek sipariş ve tek rezervasyon hareketi kalır. İki süre dolumu görevinin kendi aralarında ve elle iptalle yarıştığı senaryolar da stoğun bir kez iade edildiğini ve süresi dolmamış rezervasyonun korunduğunu doğrular.

Aynı barkodla ürün ekleme senaryosu, iki isteğin de barkod ön kontrolünü geçmesini sağlar. Benzersiz indeks sayesinde bir istek `201`, diğeri `409` döndürür. Veritabanında tek ürün ve tek açılış stok hareketi kalır.

Yerel SQL Server örneğiniz için aşağıdaki komutları çalıştırın. Test bağlantıyı açmadan önce yerel `tempdb` hedefini ve Windows kimlik doğrulamasını denetler. Açılan bağlantıda shared memory ve `tempdb` tekrar doğrulanır. Her koşu kendi şemasını ve kullanıcısını oluşturur. Şema sahipliği doğrulanamazsa temizlik durur. Windows hesabının `tempdb` üzerinde bu nesneleri oluşturma ve kaldırma yetkisi olmalıdır. Ayar tanımlı olmadığında bu SQL Server senaryoları atlanır.

```powershell
$env:NebimLab_TestSqlServer = 'Server=lpc:localhost;Database=tempdb;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
dotnet test NebimLab.sln -c Release --filter 'FullyQualifiedName~SqlServerOrderConcurrencyTests|FullyQualifiedName~SqlServerProductConcurrencyTests'
```

## Kimlik doğrulama

Swagger ve bağımsız API istemcileri JWT Bearer kullanır. Development ortamındaki yerel panel, tarayıcı oturumu için HttpOnly çerezi kullanır. İki erişim yolu da aynı rol politikalarına bağlıdır. Geçerli kimliği olmayan istekler `401`, gerekli rolü bulunmayan kimlikler `403` alır.

| İşlem | Roller |
|---|---|
| Ürün ve kategori okuma | `Admin`, `Warehouse`, `Sales`, `ReadOnly` |
| Ürün ve kategori yazma | `Admin` |
| Stok hareketi okuma ve yazma | `Admin`, `Warehouse` |
| Sipariş okuma | `Admin`, `Warehouse`, `Sales` |
| Sipariş oluşturma ve iptal | `Admin`, `Sales` |
| Sipariş tamamlama | `Admin`, `Warehouse` |

Yerel geliştirmede, çözüm kökünden aşağıdaki komutla bir saatlik test token'ı üretin. Art arda farklı roller denenecekse `--role` değerini değiştirin.

```powershell
dotnet user-jwts create --project src/NebimLab.Api/NebimLab.Api.csproj --role Admin --valid-for 1h --output token
```

Uygulama açıksa yeniden başlatın. Swagger'da **Authorize** düğmesine tıklayıp token'ı yapıştırın. Visual Studio `.http` örnekleri için token'ı aynı projenin **Kullanıcı Gizli Dizilerini Yönet** bölümünde `NebimLab:HttpClientToken` anahtarına ekleyip HTTP düzenleyicisinde `local` ortamını seçin. Token değerini kaynak dosyalarda saklamayın.

Dağıtımda `Authentication__Schemes__Bearer__Authority` ve `Authentication__Schemes__Bearer__Audience` ayarlarını güvenilen HTTPS OpenID Connect sağlayıcısına ve bu API'nin hedef kitlesine göre yapılandırın. Sağlayıcı `sub` ve rol claim'lerini içeren, RS256 veya ES256 imzalı erişim token'ları vermelidir. API kullanıcı parolası saklamaz ve token üretmez. Üretim sağlayıcısıyla entegrasyon ve nesne bazında sipariş sahipliği ayrıca ele alınır. CVE-2026-128145 nedeniyle dağıtım ortamında .NET 10.0.16 veya sonraki bir güvenlik yaması kullanın.

## Yerel yönetim

Admin oturumunda **Yönetim** ekranı stok ve sipariş özetini, hesapları, kategorileri, istek ve hata kayıtlarını gösterir. Stoklar Excel dosyasına alınabilir. Özet rapor tarayıcıdan PDF olarak kaydedilebilir.

## Mevcut durum

Ürün CRUD, DTO mapping, merkezi `ProblemDetails` hata yanıtları, FluentValidation ve barkod çakışmasına verilen `409` yanıtı mevcut. `AddUniqueProductBarcode` migration'ı geliştirme SQL Server veritabanına uygulandı. Barkod sütunu `nvarchar(50) NOT NULL` ve unique index ile korunuyor.

## Sağlık kontrolleri ve CI

- `GET /health/live` uygulamanın yanıt verdiğini kontrol eder.
- `GET /health/ready` veritabanı bağlantısını kontrol eder. Bağlantı başarısızsa `503` ve `Unhealthy` döner. İki uç nokta da token gerektirmez ve bağlantı ayrıntılarını yanıta eklemez.
- JSON istek logları HTTP metodu, rota şablonu, durum kodu, süre ve trace kimliğini içerir. Yanıttaki `X-Trace-Id` ile ilgili kayıt bulunabilir.
- ASP.NET Core'un `Microsoft.AspNetCore.Hosting` meter'ı `http.server.request.duration` ölçümünü yayımlar. Durum koduna göre istek sayısı ve hata oranı bu ölçümden çıkarılabilir. Yerel inceleme için `dotnet-counters monitor --process-id <pid> --counters Microsoft.AspNetCore.Hosting` kullanılabilir.

GitHub Actions, `main` dalına push ve bu dala açılan pull request'lerde .NET 10 ile restore, Release derleme ve izole testleri çalıştırır. Entegrasyon testleri iş akışına özel Redis ve RabbitMQ servislerini kullanır. İş akışı geliştirme SQL Server'ına veya gizli yapılandırmaya ihtiyaç duymaz. [.github/workflows/ci.yml](.github/workflows/ci.yml)

## Ürün listeleme

`GET /api/products?name=lamp&barcode=LIGHT-&inStock=true&sortBy=price&sortDirection=desc&page=1&pageSize=20`

| Parametre | Davranış |
|---|---|
| `name` | Ürün adında geçen metni arar. |
| `barcode` | Barkodun başlangıcını arar. |
| `inStock` | `true` pozitif stok, `false` sıfır stok. Parametre yoksa iki durum da listelenir. |
| `sortBy` | `id`, `name`, `barcode`, `price`, `stockQuantity`. Varsayılan `id`. |
| `sortDirection` | `asc` veya `desc`. Varsayılan `asc`. Eşit sıralama değerlerinde önce küçük `Id` gelir. |
| `page`, `pageSize` | Sayfalar 1'den başlar. Varsayılan boyut 20, izin verilen aralık 1–100. |

Filtreler birlikte uygulanır. Metin karşılaştırmaları veritabanının kurallarını izler. Yanıt gövdesi ürün dizisidir. `X-Page`, `X-Page-Size` ve `X-Total-Count` başlıkları sayfa bilgisini ve filtrelenmiş toplam kayıt sayısını verir. Eşleşme yoksa veya sayfa toplamın dışındaysa `200` ve boş dizi döner. Geçersiz sorgu parametreleri `400 ProblemDetails` döndürür.

## Ürün detayı önbelleği

`GET /api/products/{id}` isteği, Redis etkinse ürün detayını önce önbellekten okur. Önbellekte bulunmayan detay SQL Server'dan okunur ve en fazla 15 saniye Redis'te tutulur. Ürün güncelleme, arşivleme, stok hareketi ve sipariş kaynaklı değişiklikler kaydedildikten sonra ilgili anahtar silinir. Önceki bir okuma hâlâ devam ediyorsa Redis'in koşullu yazımı silinen anahtarın eski verilerle yeniden doldurulmasını önler.

Önbelleği etkinleştirmek için Redis 8.4 veya üstü kullanın ve API başlatılırken `ConnectionStrings__Redis` ile `ProductCache__KeyPrefix` değerlerini sağlayın. Örneğin izole bir yerel Redis için bağlantı `127.0.0.1:6379`, önek `nebimlab-local` olabilir. Aynı veritabanını kullanan API örnekleri aynı öneki, farklı ortamlar ayrı önekleri kullanır. Bağlantı değeri gizli bilgi içeriyorsa güvenli yapılandırmada saklayın.

Redis yoksa veya yanıt vermezse API veritabanına gider. Veritabanı ve Redis ayrı sistemlerdir. Başarısız anahtar silme işleminin ardından eski bir önbellek girdisi TTL sonuna kadar görülebilir. Kesin güncellik gereken ortamlarda önbellek kapalı bırakılabilir. Sipariş ve stok işlemleri her zaman veritabanındaki bakiyeyi kullanır. `NebimLab.ProductCache` meter'ı isabet, kaçırma, geri dönüş ve Redis hata sayaçlarını yayımlar.

Yerel entegrasyon testi için `NebimLab_TestRedis` ortam değişkenini izole Redis adresine ayarlayıp `dotnet test NebimLab.sln` çalıştırın. Test bu adres ayarlanmadığında atlanır.

## Kategoriler ve stok hareketleri

Yerel ürün panelinde kategoriye göre filtreleyebilir ve ürün formunda kategori seçebilirsiniz. `Admin` rolü **Yeni kategori** düğmesiyle kategori ekler. `Admin` ve `Warehouse` rolleri ürün satırındaki **Stok** düğmesinden giriş ve çıkış kaydeder, hareket geçmişini ve her hareketten sonraki bakiyeyi görüntüler.

- `GET /api/categories` kategorileri ada göre listeler. `POST /api/categories` kategoriyi oluşturur, `GET /api/categories/{id}` ayrıntısını döndürür. Admin rolü `PUT /api/categories/{id}` ile adı değiştirebilir. `DELETE /api/categories/{id}` yalnızca kullanılmayan kategorilerde başarılı olur. Aktif veya arşivlenmiş bir ürün bağlantısı varsa `409` döner. Ürün oluşturma ve PUT gövdesinde `categoryId` isteğe bağlıdır. PUT tam güncellemedir ve alan eksikse veya `null` ise kategori bağlantısını kaldırır. Ürün listesi `categoryId` ile filtrelenebilir.
- `POST /api/products/{id}/stock-movements` pozitif `quantityDelta` ile stok girişi, negatif değer ile stok çıkışı kaydeder. Sıfır `400`, sonuç negatifse veya tam sayı sınırını aşıyorsa `409` döner. PUT ile stok değişiklikleri ve pozitif ilk stok da geçmişe eklenir.
- `GET /api/products/{id}/stock-movements` geçmişi en yeni kayıttan başlayarak döndürür. `pageSize` varsayılanı 20, üst sınırı 100. Sonraki sayfa için son kaydın `id` değerini `beforeId` olarak kullanın.
- Ürün silme, ürünü katalogdan kaldırır ve geçmişi korur. Arşivlenen ürüne yeni hareket eklenemez. Barkod yeni bir aktif üründe kullanılabilir.

`AddCategoriesAndStockMovements` migration'ı geliştirme veritabanına uygulandı. Mevcut pozitif stoklar açılış hareketi olarak kaydedildi.

## Sipariş ve stok rezervasyonu

Yerel panelde [Siparişler](http://127.0.0.1:5209/panel/orders.html) ekranı son kayıtları ve rezervasyon süresini gösterir. `Admin` ve `Sales` stoktaki ürünlerle sipariş oluşturabilir ve rezervasyonu iptal edebilir. `Admin` ve `Warehouse` aktif rezervasyonu tamamlayabilir. Kayıt sonucu belirsiz kalırsa panel aynı istek gövdesi ve aynı `Idempotency-Key` ile yeniden denemeyi sunar.

- `GET /api/orders` son siparişleri azalan kimlik sırasıyla listeler. `status`, `beforeId` ve `pageSize` isteğe bağlıdır.
- `POST /api/orders` en fazla 50 farklı ürün içeren bir sipariş alır. Her kalemde `productId` ve pozitif `quantity`, istek başlığında boş olmayan bir UUID biçiminde `Idempotency-Key` gönderilir. İlk istek `201`, aynı anahtar ve kalemlerle tekrar `200`, aynı anahtarla değişen içerik `409` döndürür.
- `GET /api/orders/{id}` siparişi ve sipariş anındaki birim fiyatları gösterir.
- `POST /api/orders/{id}/cancel` rezervasyonu serbest bırakır. `POST /api/orders/{id}/fulfill` rezervasyonu tamamlar. Tekrarlanan aynı durum komutu stokta ikinci bir değişiklik yapmaz. Tamamlanan ve iptal edilen siparişler arasında geçiş yapılamaz.
- Rezervasyon 15 dakika içinde tamamlanabilir. Süre dolduğunda sipariş tamamlanamaz. İptal çağrısı veya etkinleştirilen arka plan görevi rezervasyonu serbest bırakır.
- Ürünlerde `stockQuantity` kullanılabilir stoktur. Rezervasyon kullanılabilir stoğu azaltır, iptal geri ekler, tamamlama ayrılmış stoğu tüketir. Aktif rezervasyonu olan ürün arşivlenemez.

`AddOrdersAndStockReservations` migration'ı geliştirme veritabanına uygulandı. Sipariş uç noktaları yerel Swagger üzerinden denenebilir.

### Sipariş olayları

Mesajlaşma etkin olduğunda yeni rezervasyon, stok hareketi ve `order.reserved.v1` olayı birlikte kaydedilir. Olayın `eventId`, `orderId` ve `occurredAtUtc` alanları vardır. Aynı idempotency anahtarının tekrar gönderilmesi ikinci olay oluşturmaz. Daha önce oluşturulan siparişler için geriye dönük yayın yapılmaz.

Yayıncı, `OrderOutboxMessages` tablosundaki bekleyen olayları geçici olarak sahiplenir. RabbitMQ onayından sonra `PublishedAtUtc` doldurulur. Bağlantı kesilirse olay sonraki denemeyi bekler. Onay ile SQL güncellemesi arasında süreç kapanırsa olay aynı kimlikle tekrar gönderilebilir. Tüketici, `ProcessedOrderReservations` tablosundaki benzersiz olay kimliğiyle tekrarları ayıklar ve kayıttan sonra RabbitMQ’ya teslim onayı verir.

Bozuk mesajlar `<önek>.order.reserved.v1.dead` kuyruğuna yönlendirilir. Tüketici geçici yazım hatasında mesajı yeniden kuyruğa alır. Quorum kuyruğunun teslim sınırı aşıldığında mesaj dead-letter kuyruğuna taşınır. Dead-letter aktarımı da broker onayı kullanır.

Mesajlaşma varsayılan olarak kapalı. `AddOrderMessaging` migration'ı geliştirme SQL Server'ına doğrulanmış yedek sonrasında uygulandı. `OrderMessaging__Enabled=true` ve `ConnectionStrings__RabbitMq` ile özellik etkinleştirilir. `OrderMessaging__QueuePrefix` ayarı aynı broker üzerinde ortamları ayırır ve varsayılanı `nebimlab` değeridir. RabbitMQ bağlantı bilgisini güvenli yapılandırmada saklayın.

Yerel RabbitMQ entegrasyon testi için `NebimLab_TestRabbitMq` değişkenini izole broker adresine ayarlayın. Bu değişken yoksa yalnızca gerçek broker testi atlanır. SQLite ile yapılan transaction ve yeniden deneme testleri çalışmaya devam eder.

Mesajlaşma açıkken `Combined` ve `Worker` rolleri, `NebimLab.OrderMessaging` meter'ına yaklaşık 30 saniyede bir ölçüm alır. `nebimlab.order_messaging.outbox.pending` henüz yayın onayı SQL'e kaydedilmemiş olayları, `nebimlab.order_messaging.dlq.ready` DLQ'da teslim bekleyen mesajları sayar. Kaynak erişilemezse ilgili ölçüm geçici olarak görünmez ve loga bir uyarı yazılır. DLQ okunurken mesaj teslim alınmaz. Birden fazla worker aynı kuyruk ve veritabanını izliyorsa bu değerleri toplamak yerine tek örneği izleyin.

```powershell
dotnet-counters monitor --process-id <pid> --counters NebimLab.OrderMessaging
```

### Outbox ve tüketici kayıtları için saklama

- Outbox olayı, yayın onayının SQL'e yazılmasından en az **30 gün** sonra ve aynı olay, sipariş ve rezervasyon zamanına ait tüketici kaydı varsa silinebilir. Bekleyen ve tüketici kaydıyla eşleşmeyen olaylar saklanır.
- Tüketici kaydı, alınmasından ve olayın oluşmasından en az **90 gün** sonra, ilgili outbox satırı yoksa silinebilir. Kayıt temizlendikten sonra gelen eski bir mesajın işlenmesi için eşleşen bir outbox olayı gerekir. Bu kural, geç kalmış ilk teslimin işlenmesine izin verir ve temizlenmiş bir olayın tekrar kayıt oluşturmasını engeller.
- Temizlik varsayılan olarak kapalıdır. Yetkili bir bakımda `OrderMessaging__RetentionCleanupEnabled=true` ile `Combined` veya `Worker` rolünde açılabilir. İş SQL Server'da açılışta ve yaklaşık saatte bir, her tablo için en eski uygun 500 kaydı işler. DLQ mesajları bu iş tarafından silinmez.

### Süresi dolan rezervasyonların otomatik serbest bırakılması

Arka plan görevi varsayılan olarak kapalıdır. Otomatik serbest bırakmayı açmak için API'yi başlatmadan önce `ReservationExpiry__Enabled=true` ayarlayın. Görev açılışta bir tarama yapar ve her taramadan sonra 30 saniye bekler. Açılış taraması daha önce süresi dolmuş rezervasyonları da kapsar.

Görev, süresi dolmuş siparişleri 100 kimliklik sayfalarla bulur. Her siparişi ayrı bir DI scope’unda tekrar okur. Stok bakiyesi, stok hareketi ve siparişin `Cancelled` durumu birlikte kaydedilir. Elle iptal ve otomatik serbest bırakma aynı stok hareketi türünü kullanır. Otomatik işlemin sipariş kimliği ayrıca uygulama loguna yazılır.

## Tedarikçi kataloğu aktarımı

`POST /api/integrations/supplier-catalog/import` gövde gerektirmez ve `Admin` rolü ister. Adaptör, `SupplierCatalog__BaseAddress` altında `products.json` dosyasını GET ile okur. [Örnek sağlayıcı yanıtı](tools/supplier-catalog/products.json)

Geçerli ürünler sıfır stokla tek transaction içinde eklenir. Aktif katalogda bulunan barkodlar atlanır. Yanıt `200 OK` ve `created` ile `skipped` sayılarını içerir. Aynı katalog tekrar işlendiğinde aynı aktif barkodlar yeniden eklenmez. Eşzamanlı bir yazım barkod çakışması oluşturursa aktarım geri alınır ve `409` döner.

Yanıt en fazla 256 KiB ve 100 kayıt olabilir. Geçici bağlantı veya HTTP hatalarında GET en fazla üç defa denenir. `SupplierCatalog__TimeoutSeconds` tüm HTTP denemeleri ve JSON okuma için ortak süreyi belirler. Varsayılan 5 saniye, aralık 1–30 saniyedir. Geçersiz sağlayıcı yanıtı `502`, eksik veya geçersiz adres `503`, süre aşımı `504` döner.

Yerel simülasyon için çözüm kökünde örnek dosyayı sunun.

```powershell
python -m http.server 5092 --bind 127.0.0.1 --directory tools/supplier-catalog
```

Ayrı bir terminalde API'yi başlatmadan önce `$env:SupplierCatalog__BaseAddress = 'http://127.0.0.1:5092/'` ayarını yapın. HTTP adresi yalnızca Development ortamında ve loopback için kabul edilir. Örnek aktarımı izole veritabanına bağlı API üzerinden çalıştırın.

## Yerel container doğrulaması

[Dockerfile](Dockerfile) aynı Release çıktısından root yetkisi kullanmayan `api` ve `worker` imajlarını üretir. API HTTP iş uç noktalarını açar. Worker rezervasyon süresi, outbox ve RabbitMQ tüketicisini çalıştırır. İki rol de sağlık uç noktalarını sunar. Normal yerel çalıştırmada varsayılan `Combined` modudur. Ayrı `migrator` imajı EF Core migration bundle'ını içerir.

[Compose](compose.yaml) izole smoke ortamını kurar. Aşağıdaki komut Linux container çalıştıran Docker, Docker Compose, Bash, OpenSSL, curl ve Python 3 gerektirir.

```bash
bash tools/deployment/smoke.sh
```

Smoke çalışması her denemede ayrı bir Compose projesi ve geçici kimlik bilgileri oluşturur. Şemayı ayrı migration işiyle kurar, API ve worker'ı kısıtlı SQL kullanıcısıyla başlatır. Yetkisiz API çağrısını, worker rota ayrımını, 100 istekli yük ölçümünü ve SQL durdurulup başlatıldığında readiness davranışını kontrol eder. Geçici proje tamamlanınca kaldırılır.

Windows üzerinde yerel SQL Server ve .NET SDK ile çalıştırmak için [yerel geliştirme](#yerel-geliştirme) adımlarını izleyin. Compose, izole container doğrulaması için isteğe bağlıdır. [Container ayarları](tools/deployment/README.md)
