# Generates layout-word.docx (python-docx); layout-word.pdf is its LibreOffice export, for BuiltInPdfToDocxLayoutTests.
import docx
from docx.shared import Pt, Inches
from docx.oxml.ns import qn
from docx.oxml import OxmlElement
d = docx.Document()
d.sections[0].header.paragraphs[0].text = "ZapDocs Test Raporu — Gizli"
fp = d.sections[0].footer.paragraphs[0]
r = fp.add_run(); 
for t,txt in (("begin",None),(None," PAGE "),("end",None)):
    if t: e=OxmlElement('w:fldChar'); e.set(qn('w:fldCharType'),t); r._r.append(e)
    else: e=OxmlElement('w:instrText'); e.text=txt; r._r.append(e)
d.add_heading("Çeyrek Satış Raporu", 1)
d.add_paragraph("Bu belge İstanbul, İzmir ve Ağrı şubelerinin üçüncü çeyrek sonuçlarını özetler. Şirketimiz ğüşıöç ĞÜŞİÖÇ harflerini doğru göstermelidir. Özel karakterler: € £ ¥ © ® ™ ° ± × ÷ ≤ ≥ ≠ → ← “tırnak” ‘tek’ … – —.")
d.add_heading("Hedefler", 2)
for t in ["Gelir artışı %12", "Yeni müşteri sayısı 340", "Maliyet düşüşü"]:
    d.add_paragraph(t, style="List Bullet")
for t in ["Birinci adım", "İkinci adım", "Üçüncü adım"]:
    d.add_paragraph(t, style="List Number")
d.add_heading("Bölge Tablosu", 2)
rows = [("Bölge","Q1","Q2","Q3"),("Marmara","1.200","1.350","1.410"),("Ege","980","1.020","1.105"),("İç Anadolu","760","801","845"),("Toplam","2.940","3.171","3.360")]
t = d.add_table(rows=5, cols=4); t.style = "Table Grid"
for i,row in enumerate(rows):
    for j,v in enumerate(row):
        t.cell(i,j).text = v
        if i==0: t.cell(i,j).paragraphs[0].runs[0].bold=True
d.add_paragraph("Tablodan sonra gelen paragraf. Rakamlar bin TL cinsindendir.")
d.add_heading("Uzun hücreli tablo", 2)
t = d.add_table(rows=3, cols=2); t.style="Table Grid"
data=[("Madde","Açıklama"),("Kapsam","Bu proje, belge dönüştürme motorunun PDF dosyalarındaki tabloları Word tablolarına doğru biçimde aktarmasını sağlamayı amaçlar ve birden fazla satıra yayılan hücreleri de kapsar."),("Süre","Üç hafta")]
for i,row in enumerate(data):
    for j,v in enumerate(row): t.cell(i,j).text=v
d.add_paragraph("Son paragraf.")
d.add_page_break()
d.add_heading("İkinci sayfa", 1)
for i in range(6):
    d.add_paragraph(f"İkinci sayfadaki {i+1}. paragraf. " + "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. "*2)
d.save("layout-word.docx")  # then: soffice --headless --convert-to pdf layout-word.docx
