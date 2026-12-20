# ZapDocs

ZapDocs is a Windows desktop document converter built with C# / WPF on .NET 10. It converts PDF to Word, Word to PDF and Word to TXT in batches, works completely offline, and uses Microsoft Word when it is installed for better fidelity, falling back to its own built-in engines otherwise.

## ZapDocs nedir

ZapDocs, Windows için geliştirilmiş, tamamen çevrimdışı çalışan bir masaüstü belge dönüştürücüsüdür. C# ve WPF ile .NET 10 üzerinde yazılmıştır. Dosyalarınızı internete göndermeden PDF, Word ve metin biçimleri arasında dönüştürmenizi sağlar.

## Özellikler

**v1 dönüşümleri**

- PDF → Word (DOCX)
- Word → PDF
- Word → TXT

**Diğer özellikler**

- **Toplu dönüşüm:** Birden fazla dosyayı sürükle bırak alanına ekleyip tek seferde dönüştürün.
- **Çıktı klasörü seçimi:** Dönüştürülen dosyaların kaydedileceği klasörü belirleyin.
- **Tema:** Açık ve koyu tema, Windows ayarlarını izler.
- **Dil:** Türkçe ve İngilizce arayüz.
- **Çevrimdışı:** Ağ bağlantısı, bulut servisi ya da harici bir araç gerektirmez.

## Dönüşüm motorları

ZapDocs iki tür dönüşüm motoru kullanır:

- **Microsoft Word:** Bilgisayarınızda Microsoft Word kuruluysa dönüşümler otomatik olarak Word ile yapılır ve biçim uyumu daha yüksek olur.
- **ZapDocs yerleşik motorları:** Word kurulu değilse ZapDocs'un kendi .NET motorları devreye girer.

Sınırlamalar:

- `.doc` (eski Word biçimi) dosyaları yalnızca Microsoft Word ile dönüştürülebilir.
- Yerleşik PDF → Word motoru metni, temel biçimleri, tabloları, üst/alt bilgiyi ve görselleri taşır. Vektör çizimler (diyagram, devre şeması) çizim olarak aktarılmaz; yalnızca etiketleri yerinde kalır. Çok sütunlu sayfalar tek sütun olarak, doğru okuma sırasıyla aktarılır.
- Taranmış PDF'ler (OCR) v1 sürümünde desteklenmez. Metin içermeyen PDF'lerin dönüştürülmesi hata ile sonuçlanır.

## Gereksinimler

- Windows 10 veya Windows 11 (x64)
- Uygulamayı çalıştırmak için: .NET 10 Desktop Runtime (kendi içinde çalışan sürüm hariç)
- Geliştirmek ve derlemek için: .NET 10 SDK
- İsteğe bağlı: Microsoft Word (`.doc` dosyaları ve daha yüksek biçim uyumu için)

## Derleme ve test

Depo kökünde şu komutu çalıştırın:

```
powershell -ExecutionPolicy Bypass -File scripts\build-and-test.ps1
```

Ya da Dosya Gezgini'nde `scripts\run-tests.cmd` dosyasına çift tıklayın.

Betik sırasıyla .NET 10 SDK sürümünü denetler, paketleri geri yükler, Release yapılandırmasında derler ve tüm xUnit testlerini çalıştırır. Microsoft Word kuruluysa Word motoru da gerçek Word ile sınanır; Word yoksa (veya `ZAPDOCS_SKIP_WORD=1` ayarlıysa) Word testleri "atlandı" (skipped) olarak raporlanır. Tüm çıktı `TestResults\test-output.txt` dosyasına, ZapDocs günlükleri `TestResults\logs` klasörüne kaydedilir.

Derledikten sonra uygulama: `src\ZapDocs.App\bin\Release\net10.0-windows\ZapDocs.exe`

## PDF → Word kalite ölçümü

Bir PDF'in Word'e dönüşümünün yazı tipi, boyut, kalın/italik, aksan ve kelime aralığı açısından PDF'e ne kadar uyduğunu ölçmek için:

1. PDF dosyalarınızı depo klasörünün yanındaki `ZapDocs-samples` klasörüne koyun. Bu klasör Git dışındadır; yoksa `scripts\fidelity.cmd` klasörü oluşturur ve ne koymanız gerektiğini yazar.
2. `scripts\fidelity.cmd` dosyasına çift tıklayın. Klasördeki her PDF yerleşik motorla dönüştürülür; Word kuruluysa Word ile de dönüştürülür ve ölçülür.

Sonuçlar `ZapDocs-samples\ZapDocs-fidelity\<PDF adı>\` klasörüne yazılır: `fidelity-<motor>.md` raporu ve `<PDF adı>.<motor>.docx` dosyası. Konsol çıktısının tamamı `ZapDocs-fidelity\fidelity-log.txt` dosyasına da kaydedilir.

Ölçütler ve dönüşüm kuralları için [docs/FIDELITY.md](docs/FIDELITY.md), sürüm notları için [CHANGELOG.md](CHANGELOG.md) dosyasına bakın.

## Sürekli entegrasyon (CI) ve kalite kapısı

Her push ve pull request'te GitHub Actions ([.github/workflows/ci.yml](.github/workflows/ci.yml)) bir Windows makinesinde şunları yapar:

1. `scripts\build-and-test.ps1` ile derler ve testleri çalıştırır. GitHub'ın Windows makinelerinde Office olmadığı için Word testleri atlanır.
2. Test özetini (toplam, geçen, kalan, atlanan) iş özetine yazar.
3. **Fidelity regresyon kapısını** çalıştırır: [tests/fidelity/baseline.json](tests/fidelity/baseline.json) içindeki her dosya yerleşik motorla dönüştürülür ve kayıtlı değerlerle karşılaştırılır.
   - `pdf-docx`: PDF → Word; hizalama, yazı tipi, boyut, kalın, italik yüzdesi `tolerancePercent` (0,5 puan) kadardan fazla düşerse, kalan ayrık aksan veya eksik kelime aralığı sayısı artarsa kapı başarısız olur.
   - `docx-txt`: Word → TXT; çıktı `tests/fidelity/expected/` içindeki onaylı metinle birebir aynı olmalıdır.
   - `expectError: true`: taranmış, şifreli veya bozuk dosyalar anlaşılır bir hatayla reddedilmelidir.
4. Test sonuçlarını ve fidelity raporlarını `test-results` adlı artifact olarak yükler.

Aynı kapıyı yerelde çalıştırmak için `scripts\fidelity-gate.cmd` dosyasına çift tıklayın. Bir değişiklik sonucu bilerek değiştiriyorsa (ör. bir iyileştirme), `scripts\fidelity-gate.cmd --update` ile taban değerleri yenileyin ve `git diff` ile inceledikten sonra commit edin. Korpusa yeni bir belge eklemek için dosyayı `tests\fidelity\corpus\` klasörüne koyup `--update` çalıştırmanız yeterli; taban değeri olmayan yeni dosya CI'da hata verir.

## Taşınabilir sürüm oluşturma

```
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

Çıktı: `dist\ZapDocs\ZapDocs.exe`

Varsayılan olarak çatı bağımlı (framework-dependent) bir sürüm üretilir ve .NET 10 Desktop Runtime gerektirir. .NET'i içinde barındıran bir sürüm için:

```
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -SelfContained
```

## Proje yapısı

| Proje | Klasör | İçerik |
| --- | --- | --- |
| ZapDocs.Core | `src\ZapDocs.Core` | Dönüştürücü arayüzleri, dönüşüm servisi, hata türleri, günlükleme |
| ZapDocs.Converters | `src\ZapDocs.Converters` | Word (COM) ve yerleşik .NET dönüştürücüleri |
| ZapDocs.App | `src\ZapDocs.App` | WPF arayüzü, ayarlar, yerelleştirme |
| ZapDocs.Tests | `tests\ZapDocs.Tests` | Birim ve entegrasyon testleri (xUnit) |

## Ayarlar ve günlük dosyaları

- Ayarlar: `%AppData%\ZapDocs\settings.json`
- Günlük dosyaları: `%LocalAppData%\ZapDocs\logs`

## Kullanılan açık kaynak kütüphaneler

| Kütüphane | Sürüm | Lisans |
| --- | --- | --- |
| DocumentFormat.OpenXml | 3.5.1 | MIT |
| PdfPig | 0.1.14 | Apache 2.0 |
| CommunityToolkit.Mvvm | 8.4.0 | MIT |
| xUnit (yalnızca testlerde) | 2.9.3 | Apache 2.0 |

## Yol haritası

- **v1.1:** Dönüşüm geçmişi, PDF → TXT, TXT → PDF
- **v1.2:** Görsel ↔ PDF, PDF birleştirme ve bölme
- **v1.3:** OCR (taranmış PDF desteği), önizleme
- **v2.0:** Eklenti sistemi
