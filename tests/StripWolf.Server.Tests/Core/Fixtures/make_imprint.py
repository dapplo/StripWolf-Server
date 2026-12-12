# Makes imprint.jpg, a generated imprint page for the OCR tests (OcrTests, OcrServerTests): python3 make_imprint.py imprint.jpg
# Needs Pillow and the Liberation Sans font (fonts-liberation); the text, the publisher and the ISBN are made up.
import sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter
text = """HAFENKANTE Verlag
1. Auflage 03/2019
© Hafenkante Verlag GmbH · Hamburg 2019
Aus dem Französischen von Lea Brun
LE PORT 1: LA MARÉE
Copyright © Éditions du Phare 2017, by Jeanne Moreau-Lys
All rights reserved
Lettering: Kai Thomsen
Druck: Nordlicht Druck, Kiel · Tel. 0431 9876543
Alle deutschen Rechte vorbehalten
Printed in Germany
ISBN: 978-3-16-148410-0
www.hafenkante-verlag.example""".split("\n")
w, h, size = 1200, 1650, 15
img = Image.new("L", (w, h), 246)
d = ImageDraw.Draw(img)
f = ImageFont.truetype("/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", size)
d.ellipse((int(w*0.12), int(h*0.3), int(w*0.12)+size*5, int(h*0.3)+size*5), fill=40)
y = int(h*0.5)
for line in text:
    d.text((int(w*0.12), y), line, fill=25, font=f)
    y += int(size*1.4)
img.filter(ImageFilter.GaussianBlur(0.5)).save(sys.argv[1], quality=70)
