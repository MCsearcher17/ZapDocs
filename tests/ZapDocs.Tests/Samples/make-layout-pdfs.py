# Generates layout-twocol.pdf and layout-tables.pdf (reportlab, DejaVu Serif) for BuiltInPdfToDocxLayoutTests.
from reportlab.lib.pagesizes import A4
from reportlab.platypus import BaseDocTemplate, Frame, PageTemplate, Paragraph, Spacer, Table, TableStyle, FrameBreak
from reportlab.lib.styles import getSampleStyleSheet, ParagraphStyle
from reportlab.lib import colors
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
pdfmetrics.registerFont(TTFont("DV", "/usr/share/fonts/truetype/dejavu/DejaVuSerif.ttf"))
pdfmetrics.registerFont(TTFont("DVB", "/usr/share/fonts/truetype/dejavu/DejaVuSerif-Bold.ttf"))
ss = getSampleStyleSheet()
body = ParagraphStyle("b", parent=ss["Normal"], fontName="DV", fontSize=10, leading=13, alignment=4)
h = ParagraphStyle("h", parent=body, fontName="DVB", fontSize=13, leading=16, alignment=0, spaceBefore=6, spaceAfter=4)
W,H = A4
def hf(c, doc):
    c.setFont("DV", 8); c.drawString(50, H-30, "Dergi of Tests, Cilt 3"); c.drawRightString(W-50, 25, "Sayfa %d" % doc.page)
doc = BaseDocTemplate("layout-twocol.pdf", pagesize=A4)
gap=20; cw=(W-100-gap)/2
doc.addPageTemplates([PageTemplate(frames=[Frame(50,50,cw,H-100,id="l"),Frame(50+cw+gap,50,cw,H-100,id="r")], onPage=hf)])
txt = "Çok sütunlu düzen testleri, okuma sırasının doğru olmasını gerektirir. Sol sütun bittikten sonra sağ sütun okunmalıdır; satırlar karışmamalıdır. "
story=[]
for s in range(1,7):
    story.append(Paragraph(f"{s}. Bölüm başlığı", h))
    for k in range(2): story.append(Paragraph(f"[{s}.{k}] " + txt*3, body))
doc.build(story)

# borderless + ruled tables
from reportlab.platypus import SimpleDocTemplate
d2 = SimpleDocTemplate("layout-tables.pdf", pagesize=A4)
data=[["Ürün","Adet","Birim fiyat","Tutar"],["Kalem","12","4,50","54,00"],["Defter","3","22,00","66,00"],["Silgi","40","1,25","50,00"],["Genel toplam","","","170,00"]]
st=[Paragraph("Kenarlıksız tablo:", body), Spacer(1,6)]
t=Table(data, colWidths=[150,60,80,80]); t.setStyle(TableStyle([("FONT",(0,0),(-1,-1),"DV",10),("FONT",(0,0),(-1,0),"DVB",10),("ALIGN",(1,0),(-1,-1),"RIGHT")]))
st+= [t, Spacer(1,12), Paragraph("Kenarlıklı tablo (ızgara):", body), Spacer(1,6)]
t2=Table(data, colWidths=[150,60,80,80]); t2.setStyle(TableStyle([("FONT",(0,0),(-1,-1),"DV",10),("GRID",(0,0),(-1,-1),0.5,colors.black),("SPAN",(0,4),(2,4)),("BACKGROUND",(0,0),(-1,0),colors.lightgrey)]))
st+= [t2, Spacer(1,12), Paragraph("Tablodan sonraki metin burada devam eder ve normal paragraf olarak kalmalıdır.", body)]
d2.build(st)
