"""Generate the AirFilter launcher and SVG preview from the native fan geometry."""
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
RES = ROOT / "app/src/main/res"
ASSETS = ROOT / "design"
ASSETS.mkdir(exist_ok=True)

# Coordinates are the same normalized blade points used by AirFilterTurbine.
points = [(.10, -.16), (.12, -.40), (.32, -.71), (.40, -.77),
          (.23, -.86), (.10, -.86), (-.02, -.80),
          (-.17, -.61), (-.21, -.33), (-.08, -.17)]
xy = [f"{54 + x * 48:.2f},{54 + y * 48:.2f}" for x, y in points]
blade = f"M{xy[0]} C{' '.join(xy[1:4])} C{' '.join(xy[4:7])} C{' '.join(xy[7:10])} Z"
ns = 'xmlns:android="http://schemas.android.com/apk/res/android"'
body = '\n'.join(
    f'<group android:rotation="{i * 22.5}" android:pivotX="54" android:pivotY="54">'
    f'<path android:fillColor="#{["86A5BB", "B7CAD7"][i % 2]}" android:strokeColor="#34536B" android:strokeWidth="0.5" android:pathData="{blade}" /></group>'
    for i in range(16)
)
circles = '''<path android:fillColor="#071523" android:strokeColor="#9DB6C9" android:strokeWidth="1.2" android:pathData="M54,6 A48,48 0,1 1,53.99,6Z" />
<path android:fillColor="#20394F" android:strokeColor="#506F88" android:strokeWidth="3.5" android:pathData="M54,10.5 A43.5,43.5 0,1 1,53.99,10.5Z" />'''
hub = '''<path android:fillColor="#28475F" android:strokeColor="#9DB6C9" android:strokeWidth="0.5" android:pathData="M54,44.16 A9.84,9.84 0,1 1,53.99,44.16Z" />
<path android:fillColor="@android:color/transparent" android:strokeColor="#84D4F4" android:strokeWidth="1" android:strokeLineCap="round" android:pathData="M56.4,51.1 A3.75,3.75 0,1 1,51.6,51.1 M54,49L54,53.3" />'''

def write_vector(name, content):
    (RES / "drawable" / name).write_text(f'<vector {ns} android:width="108dp" android:height="108dp" android:viewportWidth="108" android:viewportHeight="108">{content}</vector>\n', encoding="utf-8")

write_vector("ic_airfilter.xml", '<path android:fillColor="#152C43" android:pathData="M0,0h108v108h-108z"/>' + circles + body + hub)
write_vector("ic_airfilter_foreground.xml", '<group android:scaleX="0.67" android:scaleY="0.67" android:pivotX="54" android:pivotY="54">' + circles + body + hub + '</group>')
write_vector("ic_airfilter_notification.xml", body.replace('#86A5BB', '#FFFFFF').replace('#B7CAD7', '#FFFFFF').replace('#34536B', '#FFFFFF'))
(RES / "drawable/ic_airfilter_background.xml").write_text('<shape xmlns:android="http://schemas.android.com/apk/res/android"><solid android:color="#152C43" /></shape>\n')
(RES / "mipmap-anydpi-v26/ic_airfilter.xml").write_text(f'<adaptive-icon {ns}><background android:drawable="@drawable/ic_airfilter_background"/><foreground android:drawable="@drawable/ic_airfilter_foreground"/></adaptive-icon>\n')

svg_blades = ''.join(f'<path d="{blade}" transform="rotate({i * 22.5} 54 54)" fill="url(#blade)" stroke="#CCE0EB" stroke-opacity=".24" stroke-width=".3"/>' for i in range(16))
svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 108 108" role="img" aria-label="AirFilter turbine">
<defs>
<radialGradient id="shell"><stop stop-color="#657E96"/><stop offset=".75" stop-color="#172C43"/><stop offset="1" stop-color="#09192B"/></radialGradient>
<linearGradient id="blade" x1="25%" y1="0%" x2="100%" y2="30%"><stop stop-color="#203D56"/><stop offset=".55" stop-color="#B7CAD7"/><stop offset="1" stop-color="#506F88"/></linearGradient>
<radialGradient id="hub" cx="35%" cy="28%" r="85%"><stop stop-color="#91ABBF"/><stop offset=".6" stop-color="#243E56"/><stop offset="1" stop-color="#071727"/></radialGradient>
</defs>
<circle cx="54" cy="54" r="54" fill="url(#shell)"/>
<circle cx="54" cy="54" r="52.1" fill="none" stroke="#BCD0E0" stroke-width=".65"/>
<circle cx="54" cy="54" r="48.9" fill="none" stroke="#3C526A" stroke-width="4"/>
<circle cx="54" cy="54" r="46.2" fill="#071523"/>
<circle cx="54" cy="54" r="50.2" fill="none" stroke="#8196A9" stroke-width="1.3" stroke-dasharray=".4 6.17"/>
<path d="M18.3,14.4 A53.3,53.3 0,0 1,89.7,14.4" fill="none" stroke="var(--signal, #6F91AC)" stroke-width="1.3" stroke-linecap="round"/>
<g class="rotor" style="transform-origin:54px 54px">{svg_blades}</g>
<circle cx="54" cy="54" r="11.1" fill="url(#hub)" stroke="#9DB6C9" stroke-width=".45"/>
<path d="M56.7,50.8 A4.2,4.2 0,1 1,51.3,50.8 M54,48.3L54,53.2" fill="none" stroke="var(--signal, #6F91AC)" stroke-width="1" stroke-linecap="round"/>
</svg>'''
(ASSETS / "airfilter-icon.svg").write_text(svg, encoding="utf-8")
preview = ASSETS / "preview.html"
if preview.exists():
    html = preview.read_text(encoding="utf-8")
    html = re.sub(r"<!-- turbine:start -->.*?<!-- turbine:end -->", "<!-- turbine:start -->" + svg + "<!-- turbine:end -->", html, flags=re.S)
    preview.write_text(html, encoding="utf-8")
print("Generated AirFilter vectors and sixteen-blade SVG")
