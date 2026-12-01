"""아이콘 생성기: python3 assets/gen.py (ImageMagick 필요). 큰 것과 작은 것(48px 이하)을 따로 그린다."""
import pathlib, subprocess
D = pathlib.Path(__file__).parent

# 가면(128 격자, 중심 64,61): 얼굴(이름)은 가리고 사람은 남긴다
MASK = 'M14 38 Q34 46 64 44 Q94 46 114 38 Q116 66 100 80 Q84 92 72 78 Q68 73 64 73 Q60 73 56 78 Q44 92 28 80 Q12 66 14 38Z'
EYES = 'M33 62 Q45 49 57 63 Q45 71 33 62Z M95 62 Q83 49 71 63 Q83 71 95 62Z'

def svg(box, rx, cy, r, half, bottom, k):
    """box: 바탕 여백 · 머리 중심/반지름 · 몸통 반폭/바닥 · 가면 배율"""
    c, s = 512, 1024 - 2 * box
    return f'''<svg width="1024" height="1024" viewBox="0 0 1024 1024" xmlns="http://www.w3.org/2000/svg">
  <defs><linearGradient id="g" gradientUnits="userSpaceOnUse" x1="{box}" y1="{box}" x2="{1024-box}" y2="{1024-box}">
    <stop offset="0%" stop-color="#6366f1"/><stop offset="50%" stop-color="#8b5cf6"/><stop offset="100%" stop-color="#06b6d4"/>
  </linearGradient>
  <!-- 같은 그라데이션을 가면 좌표로 옮긴 것: 얼굴을 도려내 바탕이 비치는 것처럼 보인다 -->
  <linearGradient id="m" gradientUnits="userSpaceOnUse" x1="{(box-c)/k+64:.3f}" y1="{(box-cy)/k+61:.3f}" x2="{(1024-box-c)/k+64:.3f}" y2="{(1024-box-cy)/k+61:.3f}">
    <stop offset="0%" stop-color="#6366f1"/><stop offset="50%" stop-color="#8b5cf6"/><stop offset="100%" stop-color="#06b6d4"/>
  </linearGradient></defs>
  <rect x="{box}" y="{box}" width="{s}" height="{s}" rx="{rx}" fill="url(#g)"/>
  <g fill="#ffffff"><circle cx="{c}" cy="{cy}" r="{r}"/><path d="M{c} {cy+r*.67:.0f} L{c-half} {bottom} L{c+half} {bottom} Z"/></g>
  <g transform="translate({c} {cy}) scale({k}) translate(-64 -61)"><path d="{MASK}" fill="url(#m)"/><path d="{EYES}" fill="#ffffff"/></g>
</svg>
'''
(D/'icon.svg').write_text(svg(112, 184, 404, 168, 192, 812, 3.0))
(D/'icon-small.svg').write_text(svg(24, 220, 372, 220, 250, 930, 3.9))

def png(src, n, out):
    subprocess.run(['magick', '-background', 'none', str(D/src), '-resize', f'{n}x{n}', '-depth', '8', str(out)], check=True)
import tempfile
with tempfile.TemporaryDirectory() as t:
    sizes = (256, 128, 64, 48, 32, 16)
    for n in sizes: png('icon.svg' if n > 48 else 'icon-small.svg', n, f'{t}/{n}.png')
    subprocess.run(['magick', *[f'{t}/{n}.png' for n in sizes], str(D/'app.ico')], check=True)
png('icon.svg', 1024, D/'app-icon-1024.png'); png('icon.svg', 512, D/'icon-512.png'); png('icon.svg', 256, D/'icon-256.png')
