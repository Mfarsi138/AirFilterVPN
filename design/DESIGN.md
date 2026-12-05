# AirFilter

Native Android UI: `AirFilterArtwork.kt` and `SimpleActivity.kt`.

Palette: aviation navy `#102237`, titanium `#B7CAD7`, sky blue `#84D4F4`, active airflow `#76DFD2`, pending amber `#FFC78A`, pale steel `#EDF3F8`.

The one memorable element is the engine fan: sixteen swept blades inside a fixed intake ring. The icon and connect button use the same blade geometry. The main screen keeps a centered fan above server selection, latency controls and per-app switches. Persian text uses Android's system font for reliable shaping; the English AirFilter wordmark is bold sans serif.

Motion follows actual service state: stopped is static, starting accelerates toward 65 degrees/second, started toward 145, stopping decelerates to rest. Android animation scale is respected; motion stops at scale zero. The power glyph and status text remain stationary. State is conveyed in text as well as color.

`preview.html` is a visual preview with sample data, not a working VPN or a screenshot of an Android build. Its CSS rotation illustrates the fan; native acceleration is implemented in Compose. All final assets are vectors; no image generation or new animation dependency is required.
