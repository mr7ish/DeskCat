"""Extract supplied artwork with transparent counters and decontaminated edges."""
from pathlib import Path
from collections import deque
import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'Assets' / 'Brand'

def matte(image, text_start=None, clear_all=False):
    rgb = np.array(image.convert('RGB'), dtype=float)
    h, w = rgb.shape[:2]
    pale = (rgb[:, :, 0] > 195) & (rgb[:, :, 1] > 195) & (rgb[:, :, 2] > 185)
    outside = np.zeros((h, w), dtype=bool)
    queue = deque([(0, x) for x in range(w)] + [(h-1, x) for x in range(w)]
                  + [(y, 0) for y in range(h)] + [(y, w-1) for y in range(h)])
    while queue:
        y, x = queue.popleft()
        if outside[y, x] or not pale[y, x]:
            continue
        outside[y, x] = True
        for yy, xx in ((y-1,x),(y+1,x),(y,x-1),(y,x+1)):
            if 0 <= yy < h and 0 <= xx < w and not outside[yy, xx]:
                queue.append((yy, xx))
    if clear_all:
        outside |= pale
    elif text_start is not None:
        outside[:, text_start:] |= pale[:, text_start:]
    # Recover edge coverage against the original cream board, using nearby solid ink.
    expanded = outside.copy()
    for _ in range(2):
        padded = np.pad(expanded,1,mode='edge')
        expanded |= padded[:-2,1:-1] | padded[2:,1:-1] | padded[1:-1,:-2] | padded[1:-1,2:]
    boundary = expanded & ~outside
    solid = (~outside) & (~boundary)
    ink = rgb.copy()
    remaining = boundary.copy()
    padded_solid = np.pad(solid,8)
    padded_rgb = np.pad(rgb,((8,8),(8,8),(0,0)),mode='edge')
    offsets = sorted(((dy,dx) for dy in range(-8,9) for dx in range(-8,9)),key=lambda p:p[0]**2+p[1]**2)
    for dy,dx in offsets:
        use = remaining & padded_solid[8+dy:8+dy+h,8+dx:8+dx+w]
        ink[use] = padded_rgb[8+dy:8+dy+h,8+dx:8+dx+w][use]
        remaining[use] = False
    background = np.median(rgb[outside], axis=0)
    direction = background - ink
    alpha = np.ones((h,w), dtype=float)
    coverage = np.sum((background-rgb)*direction, axis=2) / np.maximum(np.sum(direction**2, axis=2), 1)
    alpha[boundary] = np.clip(coverage[boundary], 0, 1)
    alpha[outside] = 0
    corrected = rgb.copy()
    corrected[boundary] = ink[boundary]
    rgba = np.dstack((np.clip(corrected,0,255), np.round(alpha*255))).astype('uint8')
    rgba[alpha == 0, :3] = 0
    return Image.fromarray(rgba)

sheet = Image.open(r'C:/Users/BigFish/Desktop/DeskCat品牌标识指南展板 - 副本.png')
primary = sheet.crop((228,89,1321,350))
light = matte(primary, text_start=380)
light.save(OUT / 'primary-logo.png')
light.save(OUT / 'primary-logo-light.png')
dark = np.array(matte(primary, clear_all=True))
# Keep the three colored dots; use warm light ink for all neutral body/letter strokes.
chroma = dark[:,:,:3].max(axis=2).astype(int) - dark[:,:,:3].min(axis=2).astype(int)
neutral = (chroma < 65) & (dark[:,:,3] > 0)
dark[neutral, :3] = (236, 238, 242)
dark = Image.fromarray(dark)
dark.save(OUT / 'primary-logo-dark.png')

app = Image.open(r'C:/Users/BigFish/AppData/Local/Temp/codex-clipboard-597e830e-9e6b-4bb5-8598-9b8c18155f5a.png')
app = matte(app)
box = app.getbbox()
app = app.crop((max(0,box[0]-2),max(0,box[1]-2),min(app.width,box[2]+2),min(app.height,box[3]+2)))
app.save(OUT / 'app-icon.png')
canvas = Image.new('RGBA',(256,256))
scaled = app.copy()
scaled.thumbnail((248,248),Image.Resampling.LANCZOS)
canvas.alpha_composite(scaled,((256-scaled.width)//2,(256-scaled.height)//2))
canvas.save(OUT / 'app-icon.ico', sizes=[(n,n) for n in (16,24,32,48,64,128,256)])

# Inspect actual compositing, not a white image-viewer background.
preview = Image.new('RGB',(1160,500),'#f1f1ee')
draw = ImageDraw.Draw(preview)
draw.rectangle((0,170,1160,340),fill='#191919')
for image,y in ((light,30),(dark,200)):
    sample = image.copy(); sample.thumbnail((700,130),Image.Resampling.LANCZOS)
    preview.paste(sample,(25,y),sample)
for color,x in (('#f1f1ee',750),('#191919',940)):
    draw.rectangle((x,20,x+180,320),fill=color)
    sample=app.copy(); sample.thumbnail((160,140),Image.Resampling.LANCZOS)
    preview.paste(sample,(x+10,80),sample)
for n,x in ((16,25),(24,90),(32,170),(48,260),(64,370)):
    sample=canvas.resize((n,n),Image.Resampling.LANCZOS)
    preview.paste(sample,(x,400),sample)
preview.save(ROOT / 'design' / 'brand-refinement-preview.png')
assert np.array(light)[120,450,3] == 0, 'D counter must be transparent'
assert np.array(dark)[120,450,3] == 0, 'Dark D counter must be transparent'
print('Generated light/dark primary logos and background-free app ICO; transparent counters checked.')
