# Değişiklik günlüğü / Changelog

Biçim: [Keep a Changelog](https://keepachangelog.com/tr/1.1.0/). Her sürümün başında kısa bir İngilizce özet satırı vardır.
Format: Keep a Changelog. Each release starts with a short English summary line.

## [1.0.1] - Unreleased

_Fidelity fixes for PDF to Word conversion, plus a measurement tool. Bold text, font mapping, heading sizes, diagram text boxes, split diacritics, thin spaces, Word output post-processing and the fidelity tool._

### Eklendi

- `tools\ZapDocs.Fidelity` ölçüm aracı ve `scripts\fidelity.cmd`: PDF → Word dönüşümünün yazı tipi, boyut, kalın/italik, aksan ve kelime aralığı uyumunu ölçer ve Markdown rapor üretir.
- Word çıktısı son işlemi (`DocxStyleRestorer`): Word'ün ürettiği DOCX'te yazı tipi, boyut, kalın/italik ve kelime aralıkları PDF'ten geri yüklenir. İşlem başarısız olursa Word çıktısı olduğu gibi kalır.

### Düzeltildi

- Word → TXT (yerleşik motor): Akıllı etiket (`w:smartTag`) içindeki metin artık kaybolmuyor (Open XML SDK 3'te `SmartTagRun` sınıfı yok).
- Word → TXT: Metin kutuları (DrawingML ve VML) bir kez okunuyor; dipnotlar ve son notlar `[1]` / `[i]` işaretiyle metnin sonuna ekleniyor.
- Word → TXT: Paragraf içindeki sayfa sonu kelimeleri birleştirmiyor; izlenen değişikliklerde silinen metin atlanıyor, `w:moveTo` metni korunuyor; gizli metin (`w:vanish`) yazılmıyor.
- Word → TXT: Numaralı listeler aynı soyut listeyi paylaşan `w:num` örnekleri arasında Word gibi devam ediyor; `w:numStyleLink` ve `w:lvlOverride` destekleniyor.
- Word → TXT: İçerik denetimine sarılmış tablo satır ve hücreleri okunuyor; birleşik hücreler sütun hizasını bozmuyor. Konum sekmesi, yumuşak tire, formül metni ve C1 denetim karakterleri doğru işleniyor.
- Kalın yazı: LaTeX "Medi" (Medium) ağırlıklı yazı tipleri artık kalın olarak aktarılıyor. Başlıklar, tablo başlıkları ve "S1. Input:" gibi etiketler kalın kalıyor.
- Yazı tipi eşlemesi: NimbusRomNo9L gibi Times benzeri yazı tipleri Times New Roman'a, sans yazı tipleri Arial'e, daktilo yazı tipleri Courier New'e eşleniyor; Calibri'ye düşülmüyor.
- Başlık boyutları: Başlıklar PDF'teki gerçek boyutlarıyla (ör. 14,3 pt) aktarılıyor; alt başlıklar 11 pt'ye küçülmüyor.
- Diyagramlar: Devre şemalarındaki 146 etiket metin kutusu olarak korunuyor; yazı tipi ve boyutları PDF'teki gibi.
- Ayrık aksanlar: "ALTINTAŞ" gibi cedilla, breve, nokta ve tréma işaretleri (¸ ˘ ˙ ¨) tek harfe birleştiriliyor.
- Tablo hücreleri: Word sütunları Calibri'ye göre daralttığı için "Allowed change of V_O" gibi tek satırlık hücreler alt satıra kayıyordu; sütunlar artık gerçek yazı tipinin PDF'teki genişliğine göre genişletiliyor.
- Sayfa başlığı çizgisi: Üst bilgideki ince çizgi "kare" metin kaydırmasıyla yerleştirildiği için başlık metnini çizginin altına itiyordu; ince çizgiler artık metni itmiyor, metin PDF'teki gibi çizginin üstünde.
- Şema yazıları: Word'ün Calibri'ye göre eklediği yatay ölçekleme (%96–115) ve karakter aralığı kaldırıldı; Times New Roman etiketler PDF'teki genişlik ve boyutta görünüyor.
- İnce boşluklar: "230 V rms", "V_max = (N + 6) V" gibi LaTeX ince boşlukları (`\,`) Word çıktısında boşluk olarak geri geliyor.

## [1.0.0] - 2026-12-11

_Initial release: PDF to Word, Word to PDF and Word to TXT, with Microsoft Word or built-in engines, a batch queue, and Turkish and English UI._

### Eklendi

- PDF → Word (DOCX), DOCX → PDF ve DOCX/DOC → TXT dönüşümleri.
- Microsoft Word kuruluysa Word motoru; değilse ZapDocs'un yerleşik .NET motorları.
- Toplu dönüşüm kuyruğu, sürükle bırak alanı ve çıktı klasörü seçimi.
- Açık ve koyu tema (Windows ayarlarını izler), Türkçe ve İngilizce arayüz.
- Çıktı dosyası önce geçici dosya olarak yazılır; dönüşüm başarısız olursa yarım dosya bırakılmaz.
