# NebimLab yerel container doğrulaması

Compose yapılandırması doğrulama için geçici SQL Server, RabbitMQ ve Redis kurar. Uygulamayı Windows'ta doğrudan başlatmak için [yerel geliştirme adımlarını](../../README.md#yerel-geliştirme) izleyin.

| İmaj | Görev | SQL erişimi |
|---|---|---|
| `api` | HTTP uç noktaları ve sağlık kontrolleri | Uygulama tablolarına okuma ve yazma |
| `worker` | Rezervasyon süresi, outbox yayını, RabbitMQ tüketimi ve sağlık kontrolleri | Uygulama tablolarına okuma ve yazma |
| `migrator` | Tek seferlik EF Core migration | Geçici doğrulama veritabanında şema yetkisi |

## Yapılandırma

Dosyadan yapılandırma için container içinde `Deployment__SecretsPath=/run/secrets` ayarlayın ve dizini salt okunur bağlayın. Dosya değerleri ortam değişkenlerinden sonra yüklenir. Dosya içeriğini imaja veya Git deposuna eklemeyin.

- `ConnectionStrings__DefaultConnection` dosyası SQL bağlantısını sağlar. Smoke testi, migrator ve uygulama için ayrı geçici SQL hesapları oluşturur.
- `ConnectionStrings__RabbitMq` dosyası ve `OrderMessaging__Enabled=true` API ile worker'da birlikte ayarlanır. Ortama özel kuyruk öneki için `OrderMessaging__QueuePrefix` kullanılır.
- `ConnectionStrings__Redis` dosyası ile `ProductCache__KeyPrefix` önbelleği açar. `ReservationExpiry__Enabled=true` worker'da rezervasyon süresi işini açar.
- `/health/live` süreç yanıtını, `/health/ready` SQL erişimini ölçer. RabbitMQ teslimlerini bekleyen outbox kayıtları ve dead-letter kuyruğu üzerinden izleyin.

## Çalıştırma

Çözüm kökünden `bash tools/deployment/smoke.sh` çalıştırın. Betik geçici bir Compose projesi kurar, test eder ve kaldırır. API ve worker portları `127.0.0.1` adresine bağlanır. Günlük yerel kullanım için Visual Studio'da `http` profilini seçebilirsiniz.
