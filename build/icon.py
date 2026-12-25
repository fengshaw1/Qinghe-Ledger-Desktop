"""Regenerate the original Qinghe Windows icon. Requires Pillow only for icon design."""
from pathlib import Path
from PIL import Image, ImageDraw
from math import hypot
S = 24
img = Image.new("RGBA", (48*S, 48*S))
draw = ImageDraw.Draw(img)
mask = Image.new("L", img.size)
ImageDraw.Draw(mask).rounded_rectangle((0,0,img.width-1,img.height-1),radius=S*14,fill=255)
for y in range(img.height):
    f = y/(img.height-1)
    draw.line((0,y,img.width,y), fill=(int(36-36*f),int(188-58*f),int(148-38*f)))
img.putalpha(mask)
def curve(p0,p1,p2,p3):
    return [tuple(round(S*((1-t)**3*a+3*t*(1-t)**2*b+3*t*t*(1-t)*c+t**3*d)) for a,b,c,d in zip(p0,p1,p2,p3)) for t in (i/90 for i in range(91))]
draw.polygon(curve((23.2,23),(21,14),(27,9),(37,9))+curve((37,9),(37,18),(32,23),(23.2,23)), fill="#C5F485")
draw.polygon(curve((22.6,26),(14,26),(10,22),(10,14))+curve((10,14),(18,14),(23,18),(22.6,26)), fill="white")
for h,low in [(28,34),(34,39)]:
    path=curve((10,h),(15,h),(19,h+1.5),(24,low))+curve((24,low),(29,h+1.5),(33,h),(38,h))
    draw.line(path,fill="white",width=3*S,joint="curve")
    for x,y in (path[0],path[-1],path[91]): draw.ellipse((x-1.5*S,y-1.5*S,x+1.5*S,y+1.5*S),fill="white")
img.save(Path(__file__).parent.parent/"src/Qinghe.Desktop/Assets/Qinghe.ico", sizes=[(i,i) for i in (16,20,24,32,40,48,64,96,128,256)])
