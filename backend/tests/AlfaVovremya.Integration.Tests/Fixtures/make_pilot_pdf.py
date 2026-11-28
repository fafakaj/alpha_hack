"""Rebuild the synthetic mixed PDF using Pillow, ReportLab and Liberation Sans."""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from reportlab.lib.utils import ImageReader
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen.canvas import Canvas

font = "/usr/share/fonts/liberation/LiberationSans-Regular.ttf"
pdfmetrics.registerFont(TTFont("Fixture", font))
output = Path(__file__).with_name("pilot-invoice-contract.pdf.fixture")
pdf = Canvas(str(output), pagesize=(600, 380), invariant=True, pageCompression=True)
parties = ["ИНН поставщика: 7704301663", "Покупатель: ООО Северный цех",
           "ИНН покупателя: 7710123458", "Предмет: станок СТ-4"]
pdf.setFont("Fixture", 17)
for i, line in enumerate(["Счёт на оплату № 11", *parties, "Итого: 4 200 000,00 руб."]):
    pdf.drawString(28, 340 - i * 32, line)
pdf.showPage()
scan = Image.new("RGB", (1200, 760), "white")
pen = ImageDraw.Draw(scan)
for i, line in enumerate(["Договор поставки № 22", *parties, "Цена договора: 4 200 000,00 руб."]):
    pen.text((56, 50 + i * 64), line, font=ImageFont.truetype(font, 34), fill="black")
pdf.drawImage(ImageReader(scan), 0, 0, 600, 380)
pdf.save()
