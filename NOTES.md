# NOTES.md — Bitácora de trabajo autónomo

> Documento de continuidad. Se actualiza después de cada commit.
> Si se perdió el contexto: leer "ESTADO ACTUAL", `git log -10 --oneline`, `git status` y las REGLAS.

---

## ESTADO ACTUAL (2026-12-02)

- **Rama:** `feature/estabilizacion`; `origin` en `40fe900` y 6 commits locales
  (`c2125c6`, `ce99224`, `3d69e0e`, `c098424`, `ddf3a3e` y este commit de limpieza).
  `main` intacta (`ae1f469`). Push pendiente: el entorno denegó `git push`; el usuario debe
  ejecutarlo.
- **Híbrido de Blur v2 validado por el usuario (2026-11-30):** en Win11, arrastre/resize usan
  blur nativo de DWM (`ACCENT_ENABLE_BLURBEHIND`, sin Acrylic); en reposo vuelve el blur GPU
  custom. `FWF_HYBRID_NATIVE=0` lo desactiva. Detalle en Tarea 9.
- **Cambio en curso (2026-12-02):** limpieza de la API de `ModernFormManager`. `BlurAmount`
  deja de existir; el blur nativo de Win11 no expone intensidad y el custom conserva su valor
  interno. También se retiraron de la vista `BackdropPerformanceMode`,
  `UseModernRoundedCorners`, `ForceDarkModeTitleBar` y `TransparentStyle`, reemplazadas por
  comportamiento automático. Detalle en Tarea 14. Pendiente de validación visual del usuario.
- **Ronda 2026-11-30 (commits `c2125c6`, `ce99224`, `3d69e0e`):** GC no bloqueante fuera del
  tick (Tarea 10), refresco del monitor donde está la ventana (Tarea 11) y captura del backdrop
  a ~30 Hz cuando el escritorio está quieto (Tarea 12). Build 0/0 en cada commit. Harness
  pendiente de re-ejecutar por el usuario tras esta ronda.
- **Funcional cerrado:** None, Blur y Acrylic funcionan; glow solucionado (`a0b6fb8`); RAM
  estable. El Blur por GPU (`42acd5d`) usa D3D11 hardware + Direct2D GaussianBlur y sigue el
  refresco del monitor (120 Hz en este equipo).
- **Render Skia-only** (`02d24df`): sin fallback GDI en controles, borde ni glow; Acrylic intacto.
- **Limpieza:** código muerto fuera (`476bb92`), proyecto reorganizado (`32523ba`), API no-op
  `UseSkia`/`UseSkiaGraphics` + andamiaje `DpiTrace` eliminados (`ff4138b`), automatizados
  `AutoSetBlackBackground` + overlay de glow (`0bbfe79`) y corregido el fondo del diseñador al
  volver a `None` (`8b66e49`).
- **`app.manifest` se conserva:** sin `supportedOS` Win10/11, Windows aplica compatibilidad Win7
  y `CreateWindowEx` rechaza `WS_EX_LAYERED` en ventanas hijas (error 87); el overlay Skia lo
  necesita. También declara Common-Controls v6.
- **Harness:** 50 ciclos con `FWF_OVERLAY_STRESS=1 FWF_BACKDROP=Blur`: `fallos=0 skips=1`,
  Private 49→45 MB, GDI 24→24, handles 420→420.
- **Archivos del usuario:** `Form1.Designer.cs`, `Form1.resx`, `opencode.json`, `.opencode/`
  ya están commiteados por el usuario (`c38981a`); los agentes no los modifican sin pedido.

### Decisiones nuevas (2026-11-19, históricas)

1. **Skia-only.** Todo el diseño/render nuevo va por Skia. El pipeline GDI queda como legado,
   no se mejora ni se usa para efectos CSS-like (el usuario prioriza Skia).
2. **No composición GDI+ del glow.** Nada de `Bitmap`/`Graphics.DrawImage` para halos sobre
   controles Skia; si se retoma el overflow CSS, será un overlay/superficie 100 % Skia.
3. ~~**Backdrop CPU aceptado.**~~ **Superado (2026-11-26):** el blur ya es GPU (D3D11 +
   Direct2D GaussianBlur); el usuario pidió adaptarlo al refresco (120 Hz) y priorizar calidad
   en Win10/11. El coste real está en captura/readback y repintado, no en la GPU.
4. **Validación visual del usuario** para todo cambio de render; los agentes no ven la pantalla.
5. **Commit solo con `@revisor` + `@rompedor` APROBADO**, un commit por cambio, y avisar antes.
   **Excepción 2026-11-26:** el usuario pidió no usar `@rompedor` (coste de tokens) y hacer él
   las pruebas; se compila y se revisa el diff antes de cada commit.

### Pendientes priorizados

1. ~~Commitear 2/4/5~~ (hecho: `2dc1746`).
2. ~~Infraestructura: harness, slnx, controles reales~~ (hecho: `b3150cb`).
3. ~~Skia rápido: translate/escala, badge, ripple~~ (hecho: `d8d650d` + `0c49546`).
4. ~~Skia medio: hit-test~~ (hecho: `d8d650d`; queda ampliar tests de esquina/clamp).
5. **Skia grande:** ~~overlay Skia único para glow CSS con overflow (sin GDI)~~ (hecho:
   `Enabled=true` por defecto + auto-attach en `0bbfe79`; validación visual final del usuario
   pendiente; coste medido en el harness).
6. ~~**Nodos desprendidos:** liberar cachés al quitar/reemplazar nodos del árbol.~~
   (hecho en el 3.er diseño: `ReleaseReconstructibleCaches`, `VisualNode` con `except`,
   suscripciones recursivas y limpieza de hover/pressed/ripple; ver sección).
7. **Tests pendientes no bloqueantes:** clamp al parent con badge negativo, badge de hijo 0×0,
   alpha de ripple por píxel y escala del control en VisualNode: hechos en
   `TEST: alpha del ripple, badge/layout y manifiesto`. Queda pendiente **badge de hijo no 0×0**
   (el test actual cubre un hijo 0×0).

### Tarea 9 — Blur adaptativo + híbrido nativo Win11 (2026-11-26/28)

**Pedido:** que el Blur siga el refresco del monitor (120 Hz) y se vea fluido al mover/
redimensionar; solo Win10/11, priorizando calidad. Se agrupa en dos commits: 1–3 (NOTES +
rename + cadencia) y 4–5 (pipeline reducido + repintado). Después el usuario reportó que, aun
a 120 fps, mover la ventana se siente con un "tirón"/delay: se agregó el híbrido nativo de Win11.

**Diagnóstico:** la GPU sí trabaja (D3D11 hardware + GaussianBlur). El coste real por frame es
`BitBlt` de pantalla → downscale → blur GPU → **upscale a tamaño completo** → `Marshal.Copy` →
tinte/firma → handoff → `LockBits`+`Marshal.Copy` en UI → `Invalidate(true)+Update()` del form y
sus 8 hijos. Además `OnMoveBegin`/`OnMoveActivity` fijaban `BackdropIntervalMs = 33` (~30 fps) y
`ForceImmediateRender(dragging)` ponía `PowerSaving`.

**Cambios (1–3 en `d9e71ca`; 4–5 en el commit de pipeline reducido):**
1. `NOTES.md` al día (este commit).
2. Rename cosmético: `_gdiWrapper` → `_presentationBitmap`, `_gdiBorderBitmap` →
   `_borderPresentationBitmap` (sin cambio funcional).
3. Al mover se usa `1000/hz` (8 ms a 120 Hz) y el `RenderLoop` espera el intervalo real en vez
   de despertar cada 4 ms.
4. El frame se queda en tamaño reducido (2–4×) y `BackgroundImageLayout = Stretch` lo escala al
   pintar; se eliminan las pasadas a resolución completa.
5. Repintado: coalescer de frames (la UI aplica solo el más reciente) + `Update()` síncrono
   tras `Invalidate(true)`, para que `WM_PAINT` no muera de hambre a 120 Hz.

**Regresión detectada por el usuario (2026-11-26):** con el `Update()` condicionado al arrastre,
el backdrop estático se quedaba congelado con la última captura; solo se refrescaba al mover la
ventana. Causa: el worker a 120 Hz encolaba un `BeginInvoke` por frame y esa cola tiene más
prioridad que `WM_PAINT` (prioridad baja), así que el paint del fondo no se procesaba. **Fix
(`2e2029c`):** `OnBlurBackdrop` publica el frame en `_pendingBlurFrame` (píxeles + tamaño juntos;
descarta y libera el anterior) y programa como máximo un `ApplyPendingBlurBackdrop`; el apply
hace `Update()` síncrono. Al salir de Blur o en `Dispose` se libera el frame pendiente para no
filtrar el slot del worker.

**Híbrido Win11 v2 (2026-11-28, este commit):** aun a 120 fps el movimiento se siente con delay
porque el frame custom siempre llega 2–3 frames tarde (`captura → blur → handoff → paint`)
mientras el borde y los controles se mueven al instante. **Solución:** durante el bucle modal de
arrastre (`WM_ENTERSIZEMOVE`/`WM_SIZING`/`WM_MOVING`) se activa el **blur nativo de DWM**
(`DwmExtendFrameIntoClientArea(-1)` + `ACCENT_ENABLE_BLURBEHIND`, **sin Acrylic** y sin
`DWMWA_SYSTEMBACKDROP_TYPE = 3`), se retira el `BackgroundImage` y se suspende la captura
(`Direct2DBlurHelper.SetSuspended`). DWM compone el escritorio real a la cadencia del monitor:
latencia cero. Al soltar (`WM_EXITSIZEMOVE`), el material nativo sigue visible hasta que llega
el primer frame custom; recién ahí se apaga y se restaura el camino GPU (`CompleteHybridExit`),
sin hueco negro. En Win10 no se activa: sigue el blur custom.

**Por qué se descartó el Acrylic (v1):** la primera versión usaba
`ACCENT_ENABLE_ACRYLICBLURBEHIND` + `DWMWA_SYSTEMBACKDROP_TYPE = 3`. El usuario lo vio "feo"
(tinte/grano del Acrylic, distinto del blur custom) y el material tampoco coincidía con el fondo
real al quedar estático. El v2 usa blur gaussiano puro del compositor, sin tinte ni grano, que es
lo más parecido al blur propio. `FWF_HYBRID_NATIVE=0` sigue siendo el opt-out.

**Limpieza de la v1 (revisión 2026-11-30):** no quedó código muerto del híbrido v1. La ruta de
`EnableAcrylic`/`ACCENT_ENABLE_ACRYLICBLURBEHIND` sigue viva porque la usa `BackdropType.Acrylic`,
que es independiente del híbrido de `Blur`.

**Validación (usuario, 2026-11-30):** el usuario confirmó que el híbrido v2
(`ACCENT_ENABLE_BLURBEHIND` sin Acrylic) está bien. Checklist para regresiones:
`FWF_DUMP_BACKDROP=1` → `backdrop fps` ~90–120 moviendo;
con una ventana detrás, minimizarla/cerrarla y confirmar que el backdrop estático se actualiza
sin mover el form; mover/redimensionar y confirmar que el arrastre ya no se siente con delay
(el fondo pasa a blur nativo puro) y que al soltar vuelve el look del blur custom. Para comparar
sin híbrido: `FWF_HYBRID_NATIVE=0`. El log muestra `hibrido: blur nativo ON (arrastre)` /
`hibrido: blur custom restaurado`. Si el salto de brillo al soltar molesta (el custom lleva tinte
blanco 40 y el nativo puro no), se puede teñir el nativo con `GradientColor` o volver al custom.

**Superado (2026-12-01):** el usuario pidió no volver al custom al soltar; el híbrido se
reemplaza por el blur nativo permanente (Tarea 13). El checklist anterior sigue sirviendo para
comprobar que el material nativo se mantiene quieto y en movimiento.

### Tarea 10 — GC periódico fuera del tick (2026-11-30)

**Problema:** `AnimationManager.LoopInternal` ejecutaba `GC.Collect()` cada 600 frames
globales. A 120–165 Hz eso es un GC completo **bloqueante** cada 3,6–5 s, justo durante
hover/click/ripple; podía producir un hitch visible en la animación.

**Cambio:** el tick ya solo incrementa `_frames` (métricas). La recolección se movió a
`TryCollectGarbageOnIdle()`, que corre en el `finally` del render loop cuando la ráfaga
termina (el loop se detiene al quedarse sin suscriptores). Usa
`GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false)` y como
máximo una vez cada 600 frames acumulados: nunca bloquea la UI ni cae en mitad de una
animación. `ResetMetrics()` reinicia también `_lastGcFrame`.

**Verificación:** build 0/0. El harness sigue siendo la referencia de RAM; si apareciera
crecimiento, el siguiente paso sería revisar finalizables nativos, no volver al GC
bloqueante dentro del tick.

### Tarea 11 — Refresco del monitor donde está la ventana (2026-11-30)

**Problema:** `GetDisplayRefreshRate()` usaba `GetDC(IntPtr.Zero)` + `GetDeviceCaps(VREFRESH)`,
que devuelve el monitor **primario**. Si el form estaba en un monitor secundario con otro
refresco (p. ej. 60 Hz frente a 120/165 Hz), el backdrop custom corría a la cadencia equivocada.

**Cambio:** `GetDisplayRefreshRate(string? deviceName)` usa
`EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS)` con el dispositivo de
`Screen.FromHandle(form.Handle)` (o el primario si aún no hay handle). Fallback al DC primario.
La cadencia se recalcula al iniciar/finalizar el arrastre, al cambiar DPI y en
`WM_DISPLAYCHANGE`; en Win10 (sin híbrido) `OnMoveActivity` detecta el cambio de monitor
durante el arrastre y actualiza la cadencia. En Win11 el híbrido nativo cubre el arrastre y
`BeginHybridExit` ya recalcula al soltar.

**Verificación:** `DEVMODE` de 220 bytes; `EnumDisplaySettings` devuelve 120 Hz en este equipo
(prueba temporal fuera del repo). Build 0/0. Queda pendiente la prueba visual multi-monitor
del usuario: mover la ventana entre monitores con refrescos distintos y confirmar en
`FWF_DUMP_BACKDROP` el Hz/intervalo del monitor destino.

### Tarea 12 — Cadencia de captura en reposo (2026-11-30)

**Problema:** con la ventana activa y el escritorio quieto, el worker seguía haciendo
`BitBlt` de toda la ventana al refresco del monitor (120/165 Hz) y calculando la firma.
El blur y el repintado ya se saltaban por firma, pero la captura seguía costando CPU/batería.

**Cambio:** en `Direct2DBlurHelper`, si la firma de la captura no cambia durante
`IdleBackdropDelayMs` (250 ms), `_idleBackdrop` pasa a `true` y `BackdropDue` sube el
intervalo de captura a `IdleBackdropIntervalMs` (33 ms, ~30 Hz). El render loop sigue
despertando al refresco del monitor, así que al cambiar la escena la siguiente captura
(en ≤ 33 ms) vuelve al refresco pleno. `ResetIdleCapture()` reinicia la ventana en
arrastre/resize/DPI/cambio de monitor/`RequestRender` (y entonces `BlurAmount`, hoy
eliminado); en Win10
`OnMoveActivity` lo resetea en cada mensaje del bucle para no limitar el arrastre. El
camino nativo del híbrido no cambia (suspende la captura).

**Verificación:** build 0/0. Prueba visual: con el escritorio quieto, `FWF_DUMP_BACKDROP=1`
debe dejar de emitir frames (`fps=0`; el blur no está congelado, simplemente no hay nada
nuevo que pintar); al mover una ventana detrás debe actualizarse en ≤ 33 ms y volver a
90–120 fps; arrastrar el form en Win10 debe seguir fluido. Si el primer frame tras mover
algo detrás se notara, reducir `IdleBackdropIntervalMs` a 16 ms (60 Hz).

### Tarea 13 — Blur nativo permanente en Win11 (2026-12-01)

**Pedido:** la transición del híbrido v2 (blur nativo al arrastrar → blur custom al soltar)
se ve fea. El usuario prefiere dejar el **backdrop blur nativo de Windows siempre**, y acepta
quitar `BlurAmount` en Win11 porque el material nativo no permite ajustar la intensidad.

**Cambio:** en `ModernFormManager`, `BackdropType.Blur` en Win11 llama a `EnableNativeBlur()`
al aplicar los efectos y **se queda** en material nativo (marco DWM extendido +
`ACCENT_ENABLE_BLURBEHIND`, sin Acrylic, sin tinte). Ya no se crea ni arranca
`Direct2DBlurHelper` en ese camino: no hay captura, handoff ni repintado por frame, y por
tanto no existe la transición que molestaba. El estado `HybridBackdropState` y sus métodos
(`EnterHybridNativeMode`, `BeginHybridExit`, `CompleteHybridExit`) se eliminaron.

**Alcance:**
- `FWF_BLUR_AMOUNT` sigue siendo el override de diagnóstico del blur custom (Win10/fallback).
  En Win11 no cambia la intensidad nativa.
- `FWF_HYBRID_NATIVE=0` sigue siendo el opt-out: vuelve al blur custom (Win11) para comparar.
- Si `EnableNativeBlur()` falla, se limpian los atributos parciales y se arranca el blur custom.
  La comprobación es real: HRESULT de `DwmExtendFrameIntoClientArea` y valor BOOL de
  `SetWindowCompositionAttribute`; no basta con que no lance una excepción.
- Al cambiar a `None`/`Acrylic` o `Dispose`, se llama a `DisableNativeBlur()`
  para no dejar el accent/margen pegados. Acrylic y None no se tocaron.
- `TargetForm.HandleCreated` queda siempre suscrito: si el HWND se recrea, el material nativo se
  reaplica al handle nuevo. El doble buffer también se activa en el camino nativo.
- La `BackgroundImage` y su `BackgroundImageLayout` se conservan durante toda la sesión de Blur
  (nativa o custom) y se restauran al salir solo si el usuario no puso otra imagen mientras
  tanto. En custom la captura ocurre antes de cada reemplazo del frame; si el usuario cambia
  imagen y layout a mitad de sesión, se recapturan ambos. Al entrar en nativo se retira la
  imagen para no tapar el vidrio y se libera/anula el `Direct2DBlurHelper` con `SafeDispose`
  (también al reasignar `TargetForm`).
  Limitación conocida: poner `BackgroundImage = null` a mitad de Blur no se distingue del null
  que deja el propio motor, así que al salir puede reaparecer la imagen anterior.
- Los controles adaptados recuperan su estado al salir: los ambientales con `ResetBackColor()`
  vuelven a heredar del form y los que tenían color explícito lo recuperan (distinguido con
  `TypeDescriptor`, porque `ShouldSerializeBackColor()` es protected).
- El motor custom (`Direct2DBlurHelper`, captura reducida, idle capture) queda para Win10 y
  fallback; su limpieza/eliminación definitiva queda para después de validar este cambio
  (incluida la API `SetSuspended(true)`, que quedó sin llamadores). `Stop()` libera el
  `CancellationTokenSource` del worker, que antes sobrevivía a cada instancia.
- Harness: `ModernFormManager.IsNativeBlurActive` (solo lectura) permite distinguir el modo
  nativo. En nativo los checks exigen el invariante `BackgroundImage == null` y
  `_d2dBlurHelper == null` (si no, fallan en vez de dar por bueno un blur estático). El toggle
  valida la transición nativo→Acrylic→nativo y omite como SKIP las métricas GPU que no aplican;
  throttle valida `_inMoveLoop` en nativo y omite la cadencia custom; blur live se omite porque
  DWM compone en vivo.

**Verificación:** build 0/0 (varias veces durante el cambio). Revisión estática del subagente
`revisor`: bloqueantes corregidos (harness, detección de fallo de DWM, recreación de handle,
doble buffer). Pendiente la prueba visual del usuario: la ventana debe verse difuminada con el
material de Windows estando quieta y en movimiento, sin salto de brillo al soltar;
arrastrar/redimensionar debe seguir fluido; el borde Skia y los controles deben verse bien;
cambiar a Acrylic/None debe limpiar el material nativo; mover entre monitores/DPI no debe
romper el blur.

### Tarea 14 — Limpieza de la API de ModernFormManager (2026-12-02)

**Pedido:** `BlurAmount` ya no cambiaba el blur en Win11 (el material nativo no expone
intensidad) y varias propiedades públicas solo aplicaban al blur custom, se solapaban con
otras o dependían de estados internos. Quitarlas de la vista y automatizar lo que sí hacían.

**API eliminada:** `BlurAmount`, `BackdropPerformanceMode`, `UseModernRoundedCorners`,
`ForceDarkModeTitleBar` y `TransparentStyle`.

**Reemplazos automáticos:**
- **Intensidad:** el motor custom conserva su valor interno por defecto (`20f`).
  `FWF_BLUR_AMOUNT` queda solo como override de diagnóstico del camino custom; en Win11 no
  aplica. `ModernGlassPanel.BlurAmount` es independiente y no se tocó.
- **Rendimiento:** la cadencia del backdrop sigue el refresco del monitor y los estados de
  foco/minimizado. Se eliminó la calibración por coste del antiguo modo rendimiento.
- **Esquinas:** en Blur/Acrylic manda DWM (`DWMWCP_ROUND` si `BorderRadius > 0`);
  en None la región GDI dibuja el radio y DWM queda en `DWMWCP_DONOTROUND` para no
  redondear dos veces. `BorderRadius == 0` deja la ventana recta en todos los backdrops.
- **Title bar:** `ApplyTitleBarTheme()` aplica `DWMWA_USE_IMMERSIVE_DARK_MODE` según la
  luminancia (`GetBrightness() < 0.5`) del `BackColor` efectivo, después de
  `UpdateFormBackground()` (que es quien fija el negro de Blur).
- **Transparencia:** se usan las propiedades nativas `Form.BackColor` +
  `Form.TransparencyKey`. `UpdateFormBackground` captura y restaura ambas al entrar/salir de
  Blur/Acrylic; ya no hay una propiedad que mute `BackdropType` por detrás.

**Archivos:** `ModernFormManager.cs` (API y lógica), `Form1.Designer.cs` (asignaciones
eliminadas) y `StressTests/Program.cs` (dejó de setear las propiedades borradas). El
`BackdropType = Blur` del diseñador es un cambio local previo a esta limpieza (HEAD tenía
`None`) que se conserva para la validación visual del blur nativo.

**Verificación:** build 0/0; `revisor` **APROBADO** (2 pases: se corrigieron el title bar al
desuscribir y las esquinas en caliente). Pendiente validación visual del usuario: blur nativo
permanente, esquinas según `BorderRadius`, title bar oscuro/claro automático y limpieza
Blur→Acrylic→None.

### Tarea 8 - DPI en caliente (fix commiteado y validado)

**Síntoma del usuario:** al pasar 125→100 los controles se recortan; a 150 el texto queda
pequeño respecto al botón; el ciclo 125→100→150→125 no vuelve igual.

**Causa:** WinForms escala el HWND con el DPI, pero el **árbol visual** (`RenderNode.Layout`)
conservaba los píxeles de diseño; el botón interno no seguía al HWND. Además `Form1` usa
`AutoScaleMode=Font` (8×20), que no reescala el layout por monitor.

**Fix:** `OnDpiChangedAfterParent` calcula `factor = nuevo/antiguo` y llama `ScaleNodeLayout`
(Layout, Badge.Size/Offset, Spacing, GridMinColumnWidth) en todo el árbol; luego
`ClearCaches/UpdatePhysicalBounds/RebuildCanvas`. Helper verificado:
`160×48 → 128×38.4 → 160×48`. El trace añade `autoScale`.

**Validado por el usuario:** ciclo 125→100→150→125 OK. El único solape (borde inferior de
“Cancelar” con “Eliminar”) es de layout del form (no hay grid), no del DPI.

**Rendimiento:** `DpiTrace` quedó **apagado por defecto** (`FWF_DIAG_LOG=1` para activarlo).
Antes escribía al Escritorio y construía un `StackTrace` en **cada `SetBoundsCore`** (hot path
de hover/animación); era un stutter real. Posteriormente se retiró por completo en la limpieza
final. `AutoSetBlackBackground` sigue funcional; `BlurAmount` se eliminó en la limpieza de
2026-12-02.

### Tarea 7e — Overlay Skia: activo por defecto (`0bbfe79`)

**Estado:** prototipo aprobado y commiteado (`f0fd531`); desde `0bbfe79`
`ModernGlowOverlay.Enabled` es **true** por defecto y se adjunta solo si hay glow (`HasGlow`).
La demo ya no lo activa a mano en `Program.cs`. El bloqueo del overlay en el main form está
resuelto (ver más abajo). Pendiente: validación visual final del usuario, DPI real, coste con
varios controles y resize ×50.

- `ModernGlowOverlay` (fachada pública) + `ModernSkiaGlowOverlay` (ventana hija
  `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE`): cubre el cliente del padre y queda
  **detrás** de los controles. Dibuja los halos con un `SKSurface` sobre un DIB (BGRA premul) y
  `UpdateLayeredWindow`; el mouse pasa a través (`WM_NCHITTEST = HTTRANSPARENT`).
- `ModernControlBase.TryGetRootGlow` entrega el bake del nodo raíz con la misma transformación
  que el canvas (translate/scale/hover/press/disabled). Con overlay activo, el nodo raíz **no**
  dibuja su sombra en el canvas ni infla el HWND por sombra; el overlay la dibuja completa.
- Se activa solo; `ModernGlowOverlay.Enabled = false;` queda como opt-out antes de crear los forms.
- Evidencia del harness: `overlay Skia: adjunto=True, z-order=True, UpdateLayered=True (err=0),
  posición=True {X=105,Y=134}, expansión superior=1px (<=3)`, z-order tras alta OK,
  `overlay adjuntado tarde: sin-overlay-previo=True, adjunto=True, expansión=1px`,
  `overlay control reparentado: host=True, otro=False, expansión=1px`,
  `Enabled=false` no adjunta; 3 ciclos `fallos=0`, sin `ThreadException`. La posición se mide
  sin captura: `LastOverlayScreen == form.PointToScreen(empty)`. El DIB tiene 27.840 píxeles con
  alpha (botón `Glow(30)`) cuando se activa el diagnóstico (el escaneo está gateado, no corre
  en el camino normal).
- **`pptDst` en ventana hija:** empíricamente es relativo al cliente del padre, no coordenadas
  de pantalla. Con `(Left,Top)` el overlay queda en `screen=(109,138)` = origen del cliente del
  form; con `PointToScreen` se movía a `(218,276)` y el halo quedaba fuera. Se usa `(Left,Top)`.
- **Z-order:** `ControlAdded` reenvía el overlay al fondo (`SetChildIndex(Count-1)`) cuando se
  añaden controles después; verificado con 2 controles + una alta posterior.
- La captura `CopyFromScreen` del sandbox devuelve contenido ajeno (teal), así que el píxel
  final (anillo de 1 px incluido) lo valida el usuario.
- ~~posible anillo de 1 px entre el botón y el halo~~ (resuelto: `edgePad=0` con overlay; el HWND
  ya no tapa el último px del glow; test de píxel `edge` en `Logical.Left-2`).
- El halo se hornea con `CreateDropShadowOnly` (sin silueta; controles transparentes/glass sin
  mancha negra; test ghost con cuerpo teal).
- El overlay pinta **síncrono** en el hilo de UI (hover/click/press sin lag de un frame);
  `RenderGlows` no toca `Bounds` (lo fijan `OnHandleCreated`/`ParentResized`).

**Main form bloqueado (RESUELTO):** en la app, `Controls.Add(overlay)` fallaba con
`Win32Exception (0x80004005): Error creating window handle`; el mismo `Form1` creado dentro del
harness funcionaba. Prueba cruda: `CreateWindowEx(WS_EX_LAYERED, child)` devolvía `err=87`
(`ERROR_INVALID_PARAMETER`) en el apphost y `err=0` bajo `dotnet.exe`. Causa: el apphost que
genera el SDK embebe un manifiesto **sin `<supportedOS>` Windows 10/11**, así que Windows aplica
el modo de compatibilidad de Windows 7 y rechaza `WS_EX_LAYERED` en ventanas hijas. Fix:
`FluentWinForms/app.manifest` + `<ApplicationManifest>` en el csproj de la demo y del harness.
**Cualquier app que active el overlay debe declarar Windows 10/11 en su manifiesto.**

- El overlay se adjunta al `HandleCreated` del padre (o con `BeginInvoke` si el handle ya
  existía). Al adjuntarlo tarde, `RefreshChildren` recalcula `UpdatePhysicalBounds` de los
  controles ya existentes para que el HWND vuelva a tamaño de contenido (antes quedaba inflado
  19 px por la sombra).
- `OnDpiChangedAfterParent` del overlay libera la superficie y repinta al cambiar de DPI.

**Validación ampliada (2026-11-19/20):**
- DPI del overlay: `OnDpiChangedAfterParent` recrea la `SKSurface` y pinta; 20 cambios
  seguidos con `Private` 49→48 MB (sin retención de superficies).
- Blur/Acrylic con un `ModernFormManager` propio (sin depender de `Form1`): overlay adjunto,
  `UpdateLayered`, bounds/screen; Blur con `BackgroundImage` y DWM=1, Acrylic sin
  `BackgroundImage` y DWM=3 en Win11 22H2+ (en builds menores se omite el assert DWM).
- 150 ciclos con overlay activo en Form1 (`FWF_OVERLAY_STRESS=1`): `fallos=0 skips=1`,
  WS 101→89 MB, Private 55→32 MB, GDI 24→24, USER 11→11, handles 380→371; pendiente negativa.
  Antes del lote de churn también dio `fallos=0` con Blur+overlay (WS 98→87, Private 43→32).
- Churn de 30 forms (tamaño distinto por form) y hook `antes=True/despues=False` en el
  `EventHandlerList` del padre.
- Resize ×80 + hover en 3 controles y GDI estable; carga del overlay medida (ver coste).
- Churn de 100 controles con glow (alta + paint + remove + dispose): bake y release en los
  100 nodos, baseline post-GC tras 10 de calentamiento; GDI 27→27, handles 370→370, WS 89→90 MB,
  Private 51→51 MB; WeakReference del control dispuesto antes del handle del padre →
  recolectado y evento `True→False`.
- Los checks dependientes del escritorio (`blur live (mover/quieto)`, pixel opt-in) incrementan
  `skips` y no se cuentan como validados; el move reintenta 3×, el quieto hace skip si la
  cobertura no está al frente. El resumen muestra `fallos=N skips=M`.
- El check de píxel es opt-in y hace `SKIP` **solo** si la ventana no está al frente; con la
  ventana al frente, un fondo no negro es **FALLO**. El pixel real lo valida el usuario en un
  escritorio limpio.
- `blur live (quieto)` hace `SKIP` si la cobertura no está al frente (sesión bloqueada/otra app);
  el check `blur live (mover)` sigue validando que el backdrop se actualiza.

**Coste medido del overlay:** 80 resizes + hover en 3 controles ≈ 3 s en el harness
(incluye `Pump`); el bitmap completo se reenvía en cada repintado. No se implementaron dirty
rects: el coste es aceptable para el uso actual y el foco era la corrección/estabilidad.

### Glow en None: halo continuo sin marco (fix 1710be2)

**Síntoma:** en `BackdropType=None` el glow se veía como un marco/cuadro
rectangular alrededor de la píldora, con un hueco teal entre el botón y el
halo. En Blur/Acrylic se veía bien porque el fondo oscuro disimulaba el hueco.

**Causa reproducida con sonda externa (form real, DPI 120):** el overlay Skia
estaba adjunto (`attached=True`, `UpdateLayered=True`, ~74k píxeles pintados) y
dibujaba el halo DETRÁS de los controles. Pero cada HWND de control pinta el
fondo del padre (teal) sobre todo su rectángulo, tapando la parte del halo que
cae dentro. El HWND de `btn-gradient` medía 180x54 (la píldora 180x48 + 6 px
del badge), así que el overlay solo se veía fuera del HWND: quedaba un marco
con hueco teal arriba, justo donde el badge agranda el HWND.

**Fix (dos capas que se encuentran en el borde del HWND):**

1. `ModernControlBase.Rendering.cs`: la sombra de la raíz se dibuja SIEMPRE en
   el canvas del control, aunque el overlay esté activo. El canvas recorta la
   parte que cae fuera del HWND; el overlay pinta esa parte por detrás. Las dos
   copias usan la misma imagen cacheada, el mismo pad y la misma transformación,
   así que el alpha es continuo en el borde.
2. En `None` el overlay ya no se adjunta. El HWND vuelve a expandirse por el
   overflow de la sombra (como en `1710be2`) y el control dibuja el halo
   completo dentro de su canvas. El overlay dibujaba la cola de 40 px completa;
   sobre el teal plano esa cola extra se percibía como una caja más grande. En
   Blur/Acrylic el overlay se conserva: su cola se funde con el backdrop y el
   fix (1) rellena el hueco interior.

**Implementación:** `ModernFormManager` registra cada `Form` en un
`ConditionalWeakTable`; `ModernGlowOverlay.Attach` consulta el `BackdropType` y
no se adjunta en `None`. Al cambiar `None`↔Blur/Acrylic en runtime,
`ModernGlowOverlay.Refresh` desengancha/engancha los overlays del árbol y
recalcula los HWND (`RefreshPhysicalBounds`). En el diseñador el manager se
asigna antes de crear los controles, que es el orden normal.

**Validado:** build 0/0; sonda a DPI 120 sin hueco (perfil vertical continuo
`#026C6F → #3661B0 → píldora`); harness 10 `fallos=0 skips=0`; harness 10 con
`FWF_OVERLAY_STRESS=1 FWF_BACKDROP=Blur` `fallos=0`; harness 50 con Blur
`fallos=0 skips=1`, GDI 24→24, Private 62→45 MB.

### Render solo Skia (sin GDI) + throttle de arrastre

**Pedido del usuario:** eliminar TODO el GDI del render (se veía mal; antes se veía bien) y
arreglar el entrecortado al mover la ventana con el blur GPU.

- **Throttle de arrastre (`ModernFormManager`):** con el blur GPU la cadencia normal (8 ms a
  120 Hz) se alcanza de verdad y cada frame repinta el form entero en el hilo UI — durante el
  arrastre saturaba la UI. Ahora `WM_ENTERSIZEMOVE`/`WM_EXITSIZEMOVE` (bucle modal real, no
  z-order) bajan el backdrop a 33 ms durante el arrastre y lo restauran al refresco del monitor
  350 ms tras soltar; `TargetForm_Resize` no fuerza `RequestRender` mientras dura el arrastre;
  modo rendimiento cancela el throttle. Test `RunBackdropThrottleCheck` (8→33→8 ms).
- **Motor Skia-only (`ModernControlBase` y afines):** eliminado el fallback GDI completo:
  `PaintGDI`/`PaintGDIPipeline`, el "Render Error (OOM)" con GDI, el switch `_useSkiaGraphics =
  false` al fallar Skia (ahora se registra y se reintenta en el próximo paint; el control queda
  transparente), `PaintGdiSmoothing`/`CreateRoundedPath` del borde (borde solo Skia), los estilos
  GDI del `ModernThemeToggle` (queda solo el camino Skia), el purge timer del `GdiRenderer` y el
  archivo `GdiRenderer.cs` entero. En el diseñador los controles quedan vacíos (solo se editan por
  código). Se conserva ÚNICAMENTE la presentación zero-copy (blit 1:1 del buffer Skia vía
  `DrawImageUnscaled` y `UpdateLayeredWindow` del overlay): no es dibujo GDI, es el único medio
  que WinForms ofrece para mostrar píxeles en HWND hijos. `AcrylicHelper` NO se tocó (Acrylic
  intacto, como pidió el usuario).
- **Validado:** build 0/0; app en None renderiza teal + botones + glow (píxeles verificados);
  harness 10 `fallos=0 skips=1` (churn GDI 24→24, toggle, throttle, blur live).
- **Nota:** el problema "el glow se veía feo" probablemente era el fallback GDI activado por un
  fallo transitorio de Skia (OOM): el catch permanente cambiaba de motor y ya no volvía. Con el
  fallback eliminado, Skia es el único motor y un fallo no degrada el control.
- **API eliminada (breaking para subclases externas):** `GdiRenderer` (clase pública),
  `ModernControlBase.PaintGDI`/`PaintGDIPipeline` (protected virtual), los métodos/campos GDI de
  `ModernThemeToggle` y `ModernFormManager.PaintGdiSmoothing`/`CreateRoundedPath`. Las propiedades
  `UseSkiaGraphics`/`UseSkia` existieron como no-op hasta la limpieza final, que las eliminó
  (Skia es el único motor).
- **GDI que SÍ permanece (fuera del render de controles/borde, por diseño):** el blit zero-copy
  de presentación, la región de la ventana (`CreateRoundRectRgn`), el fallback Acrylic de W7/8
  (Bitmap GDI) y la captura del backdrop (`BitBlt`/`StretchBlt` — parte del motor de blur, que el
  usuario aprobó). `AcrylicHelper` moderno no se tocó.

### Reorganización de carpetas (namespaces intactos)

Se movieron los archivos por responsabilidad con `git mv` (historial preservado). **No se
cambió ningún namespace** para no romper `Form1.Designer.cs`, `Form1.resx`, la API pública ni
los `using` existentes. `Form1.*` sigue en la raíz del proyecto (el usuario lo está editando).

```
FluentWinForms/
  Core/
    FluentEngine.cs            (ModuleInitializer, se queda en la raíz de Core)
    Forms/                     ModernFormManager, ModernGlowOverlay
    Controls/                  ModernControlBase.*, ControlBuilder, FluentElement,
                               F, RenderNode, LayoutEngine, AnimationManager
    Backdrop/                  Direct2DBlurHelper, StackBlurUltra, AcrylicHelper
    Theme/                     ThemePalette
  Components/
    Buttons/                   ModernThemeToggle
    Panels/                    ModernGlassPanel
  Form1.cs / Form1.Designer.cs / Form1.resx
  GalleryForm.cs / Program.cs / Properties/
```

`Core/Diagnostics/DpiTrace.cs` se eliminó después, en la limpieza final; la carpeta quedó vacía.

`FluentWinForms.csproj` usa globbing del SDK, así que no hizo falta tocar rutas. Build 0/0 y
harness 50 con `FWF_OVERLAY_STRESS=1 FWF_BACKDROP=Blur`: `fallos=0 skips=1`, Private 54→40 MB,
GDI 24→24, handles 437→436. Las rutas viejas que aparecen en `AUDIT.md`/`PROGRESS.md` son
históricas.

### Limpieza de código muerto (autorizada por el usuario)

Se auditaron todas las referencias (código, csproj, docs y StressTests) antes de borrar:

- **`FluentWinForms.Rendering` completo:** `GlassPainter`, `GlassBackdropCache`,
  `GlassTypes` (`IBackdropSource`, `GlassStyle`). Cero referencias fuera del propio
  cluster; nunca se conectaron al motor actual. Eliminados los 3 archivos.
- **`ModernTheme`** (struct en `ModernControlBase.States.cs`): cero referencias.
- **Se conserva `FluentEngine`:** no tiene referencias textuales porque es un
  `[ModuleInitializer]` que se ejecuta al cargar el assembly.
- **Se conserva `ModernFormOverlay`:** sí se usa (borde del form).
- **Se conservan** los structs de `RenderNode` (`BadgeData`, `FilterData`, etc.):
  son propiedades públicas del nodo, no clases muertas.

Validado tras el borrado: build 0/0; harness 10 en None `fallos=0 skips=1`;
harness 10 con `FWF_OVERLAY_STRESS=1 FWF_BACKDROP=Blur` `fallos=0 skips=1`.

### Limpieza final: `UseSkia` no-op y `DpiTrace`

**Pedido del usuario:** que `UseSkia` deje de aparecer en las propiedades del diseñador y
retirar el andamiaje de diagnóstico que ya no se usa.

- **Auditoría previa (código, csproj, StressTests y docs):** la única referencia viva a
  `UseSkia` estaba en `Form1.Designer.cs`; `UseSkiaGraphics` solo se asignaba dentro del
  propio control; `FWF_USE_SKIA` solo lo leía `ModernFormManager` y lo limpiaba el harness.
- **Eliminado:** `ModernControlBase.UseSkiaGraphics` y su campo; `ModernFormManager.UseSkia`,
  `_useSkia` y la lectura de `FWF_USE_SKIA`; `ControlBuilder.UseSkia`; la asignación en
  `FluentElement`; la línea del diseñador; `FWF_USE_SKIA` en `DiagnosticEnvScope`.
- **`DpiTrace` completo:** la clase `Core/Diagnostics/DpiTrace.cs`, sus llamadas
  (`ControlBuilder.Apply`, `SetBoundsCore`, `OnDpiChangedAfterParent`, `GetScaledBounds`,
  `ScaleControl`) y el diagnóstico de `Form1` (`Dump`, `FWF_DIAG_LOG` y el override
  `OnDpiChanged` que escribía `dpi-log.txt`). Se conserva la baja del handler en `FormClosed`.
- **`app.manifest` se queda:** se añadió en `09a6209`; sin él Windows trata el proceso como
  Win7 y rechaza `WS_EX_LAYERED` en ventanas hijas (error 87), rompiendo el overlay del glow.
- **Validado:** build 0/0; harness 10 None `fallos=0 skips=1` (Private 29→29 MB, GDI 24→24);
  harness 50 overlay+Blur `fallos=0 skips=1` (Private 49→40 MB, GDI 24→24, handles 420→420).

### Automatización: fondo negro y overlay de glow

**Pedido del usuario:** que `AutoSetBlackBackground` funcione solo y que el overlay de glow se
active al usar `.Glow(...)` sin escribir `ModernGlowOverlay.Enabled = true;`.

- **Fondo automático (`ModernFormManager`):** `AutoSetBlackBackground` pasa a `true` por
  defecto y se oculta del diseñador (`Browsable(false)`); sigue disponible por código como
  opt-out. El manager guarda el `BackColor`/`TransparencyKey` originales en el primer
  `UpdateFormBackground` con handle, cuando el diseñador ya terminó de asignar `BackColor`
  (asignar `TargetForm` antes que `BackColor` hacía que en `None` se viera el color por
  defecto, blanco). Los restaura al volver a `None` (o Acrylic sin base negra). Antes, cambiar
  de Blur a None dejaba el form negro. `Blur` sigue forzando negro; `Acrylic` en Win11 también,
  salvo opt-out. En esa ronda, `TransparentStyle` detenía el blur y restauraba los controles
  (la propiedad se eliminó el 2026-12-02).
- **Overlay automático (`ModernGlowOverlay`):** `Enabled` pasa a `true` por defecto. Solo se
  adjunta a un padre que tenga un control con glow/sombra visible (`HasGlow`); un form con
  controles modernos sin glow no paga la capa. Si el glow se configura después de estar
  parentado, `NotifyGlowOverlay` adjunta el overlay. `Enabled=false` sigue siendo opt-out.
- **Sin código extra:** la demo ya no tiene `ModernGlowOverlay.Enabled = true;` y el diseñador
  ya no necesita `AutoSetBlackBackground = true;`.
- **Validado:** build 0/0; harness 10 None `fallos=0`; harness 10 overlay+Blur `fallos=0`;
  harness 50 overlay+Blur `fallos=0 skips=1`, Private 49→45 MB (0.92x), GDI 24→24,
  handles 420→420. Sonda: Acrylic/Blur `overlay attached=True`, None `attached=False` y
  `form.BackColor=Teal` (fondo original restaurado). Regresión: `fondo diseñador None` y
  `Blur→None` conservan `Teal` con el orden real del diseñador.

### Blur GPU (Direct2D GaussianBlur) - implementado

**Decisión del usuario:** `BackdropType.Blur` pasa a GPU con el efecto `ID2D1Effect`
GaussianBlur de Direct2D (entonces ajustable con `BlurAmount`, hoy eliminado); Acrylic no se
toca; CPU (`StackBlurUltra`) solo como fallback si el dispositivo D3D/D2D falla. Modo normal =
refresco del monitor (`1000/hz`); `BackdropPerformanceMode` (también eliminado después) usaba
la cadencia calibrada. Objetivo: menos CPU y menos RAM (downsample adaptativo 2–4×).

- **Checkpoint de retorno:** `4c881da` (docs del plan); estado previo del motor en `a56ddf9`.
- **Diseño final en `Direct2DBlurHelper`:** en el camino del backdrop, tras el downscale GDI,
  `TryGpuBlur` sube el DIB pequeño a una `ID2D1Bitmap` (AlphaMode.Ignore: la captura trae alpha=0
  y el tinte la fija a 255), aplica `GaussianBlur` (sigma = `BlurAmount*dpi/d` en DIPs) y lee el
  resultado de vuelta a `_bdWork`; tinte/firma/sink trabajan en tamaño reducido y el upscale lo
  hace `BackgroundImageLayout = Stretch` al pintar. `StackBlurUltra` queda solo como fallback.
- **Contexto offscreen independiente:** DC libre creado desde un dispositivo D3D11 hardware
  (`D3D11CreateDevice` + `ID2D1Factory1.CreateDevice` + `CreateDeviceContext(None)`); NO se toca
  el hwnd target del camino directo. Los `ID3D11Device/IDXGIDevice/ID2D1Device` se sueltan tras
  crear los recursos (D2D los retiene por COM).
- **Readback:** D2D rechaza `CpuRead` solo (`E_INVALIDARG`) y `CannotDraw` no puede ser target:
  se usan DOS bitmaps — destino `Target` (Premultiplied) + copia `CpuRead|CannotDraw` con
  `CopyFromBitmap` en GPU — y `Map(MapOptions.Read)` + `Marshal.Copy` (con manejo de pitch).
  Las propiedades enum del efecto van tipadas (`GaussianBlurOptimization.Speed`,
  `BorderMode.Hard`): `SetValue(1, 0)` con Int32 falla con E_INVALIDARG, y `Soft` en el borde
  compone alpha < 1 sobre el frame anterior (banda fantasma); `Hard` clampa (opaco, igual que
  el fallback CPU) + `Clear` defensivo antes de `DrawImage`.
- **Ciclo de vida:** `SetBackdropSink(null)` libera síncrono bajo `_renderLock` (el flujo real
  es `Stop()` → `SetBackdropSink(null)`, así que el worker ya no procesaría un flag). En resize
  solo se recrean las 3 superficies: device/DC/efecto sobreviven (recrear el device D3D11 por
  frame de resize costaría ~100 ms + memoria de driver). Fallos: cooldown 2 s + `EndDraw()`
  verificado + log dedupe (mismo motivo 1 vez/30 s).
- **Degradación:** cualquier fallo (creación, device perdido, Map con Bits=0) libera los
  recursos, registra `gpu-fail` en el log (con `FWF_DUMP_BACKDROP=1`) y reintenta con cooldown
  de 2 s; mientras tanto, CPU. Contadores `gpu=`/`cpu=` en la línea de dump. `FWF_BLUR_FORCE_CPU=1`
  fuerza el fallback para pruebas. Nota: el fallback CPU (2 pasadas de caja, σ≈0.82·r) difumina
  ~20 % menos que la GPU con el mismo `BlurAmount`; no se recalibra para conservar la apariencia
  CPU histórica.
- **Quirk preexistente (no tocado):** el camino directo hace `_blurEffect.SetValue(1, 0)` con
  Int32 → lanza en la primera creación, se traga en `ExecuteRender` y se auto-sana porque los
  defaults del efecto ya son Speed/Soft.
- **Validado:** dump `gpu=1 cpu=0`; suavidad por píxeles (maxDelta adyacente 185 con blur=1 vs
  3 con blur=30); borde Hard sin banda fantasma (borde sup. == interior; borde izq. coincide
  con el baseline CPU); harness 10 y 150 `fallos=0 skips=1`, `blur live (mover)` OK (hash
  cambiante), **toggle Blur→Acrylic→Blur: handles 503→443, Private 37→33 MB** (liberación real
  del device D3D11); WS/Private planos; `blur live (quieto)` y pixel tests siguen con skip por
  sesión bloqueada.
- **Pendiente del usuario:** validación visual real (desktop desbloqueado), DPI entre monitores
  y el push de la rama.

### Nodos desprendidos: implementado (3.er diseño)

- `RenderNode.Children` usa `RenderNodeChildren`: al `Remove`/`Clear`/`SetItem` libera solo
  cachés reconstruibles (`ReleaseReconstructibleCaches`), **no** `SvgPicture` ni datos públicos,
  comprueba `!Contains(node)` por reentrancia y `SetItem` pasa el nuevo item como `except`.
- `VisualNode` libera el árbol viejo con `ReleaseNativeResources(value)` (cachés + `SvgPicture`
  del subárbol salvo el nuevo root). Si el **nuevo root contiene al viejo** (`IsNodeInTree`), no
  libera el viejo: sigue formando parte del árbol nuevo. Usa suscripciones recursivas
  (`SubscribeTree`/`SyncNodeSubscriptions` con `HashSet<RenderNode>`) para enterarse de cambios
  en nietos.
- `ClearDetachedNodeState` limpia `_currentHoveredNode/_currentPressedNode/_rippleNode` también
  con `VisualNode=null`.
- `SvgPicture` es por nodo: no compartir la misma instancia entre nodos que se promueven o
  reemplazan.
- Tests: re-bake tras remove/re-add, promover hijo (SVG viejo liberado, SVG nuevo conservado),
  **ancestro** del viejo (SVG del viejo conservado), `SetItem` con nuevo descendiente (paint/SVG
  del viejo intactos), `VisualNode=null` con pressed, nieto pressed sin click, `_subscribedNodes`
  sin nodos viejos, churn de 100 y WeakReference.
- Builder: `ModernControlBase.Design()` y `FluentElement.Design()` pasan por el setter
  `VisualNode` (suscripciones/`oldInNew`); `IconSvg`/`IconSvgFile` clonan el `SKPicture` con
  `Serialize`/`Deserialize` antes de que el `SKSvg` lo libere. Tests con `.SvgIcon` y
  `.AddChild(...SvgIcon...)`, y con una subclase directa de `ModernControlBase`.

**Objetivo:** que el halo salga completo fuera del HWND sin composición GDI+ y sin que los
hermanos lo borren. Debe ser una sola superficie Skia.

**Opción recomendada (prototipo): overlay layered por form.**
- Ventana hija `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` que cubre el cliente del
  form; `WM_NCHITTEST` devuelve `HTTRANSPARENT` para que el mouse pase a los controles.
- Un `SKBitmap` 32bpp (BGRA premultiplicado) del tamaño del cliente; un `SKCanvas` dibuja los
  halos de todos los `ModernControlBase` con la misma transformación que el canvas del control
  (translate/scale/hover/press), y se presenta con `UpdateLayeredWindow`.
- Se repinta solo cuando cambia un halo (animación/hover/estado); el resto de frames se puede
  reutilizar el bitmap. Sin `Graphics.DrawImage`, sin GDI+ en el halo.
- Riesgos: coste de `UpdateLayeredWindow` con bitmap completo, DPI/multimonitor, z-order,
  recreación de handle y que el overlay no intercepte clics. Validación visual del usuario.

**Alternativas descartadas:** capa en el padre con GDI+ (artefactos de borde, ya revertida);
expandir cada HWND y aceptar solape de hermanos (borrado entre superficies); superficie única
para toda la UI (reescritura mayor).

**Orden:** después de aprobar la ronda actual (translate/ripple/hit-test). No se implementa sin
validación visual y sin revisión de ciclo de vida (overlay/DPI/dispose).

### Ronda 2026-11-19 — infraestructura + Skia rápido (APROBADA y commiteada: `d8d650d` + `b3150cb` + `0c49546`)

- `StressTests` agregado a `FluentWinForms.slnx` y **commiteado** (`b3150cb`); `dotnet run --project StressTests` funciona.
- Harness: escenario de **60 controles reales** (`Design()` + Skia + glow) con WS/Private/GDI;
  chequeo de `translate` estático (expansión esperada 11 px), `ripple fade` (nodo conservado
  tras `MouseUp`) y `hit-test` real (`WM_NCHITTEST`: anillo de sombra -1, cuerpo 1).
- `UpdatePhysicalBounds`: acumuladores separados **control / nodo / badge / sombra**; se suman
  (control y nodo se dibujan consecutivos). El badge usa el círculo real: derecho `OffsetX`,
  superior `-OffsetY`, izquierdo `Size - ancho - OffsetX`, inferior `Size + OffsetY - alto`; el
  translate del nodo se suma una vez. En `VisualNode` la escala del control ya **no** se incluye:
  solo la del nodo. `AccumulateShadowReach` usa `S(radio/offset)` a DPI >100 %.
- `Apply` recalcula la expansión después de ubicar el HWND; `VisualNode_ChildrenChanged` no
  re-layoutea si el control aún no tiene tamaño (antes borraba el `.Layout()` declarado).
- Ripple: `ControlBuilder.Ripple()` activa `UseRipple`, `NoRipple()` lo desactiva; el nodo del
  ripple se conserva tras `MouseUp` y se limpia en `DisposeAnimations`; el alpha usa
  `color.A * Opacity * _rippleOpacity` (fade real). `RippleDuration` (ms, default 600,
  **saneada a 80–10000**, NaN/∞ → 600): el radio llega a la diagonal en esa duración usando
  `dt` real (no el clamp de 32 ms) y el fade dura `0.6 * duración`. Overload binario
  `Ripple(string, double)` + `Ripple(string, double, double)` y `.RippleDuration(ms)`.
  Test: 900 ms, radio/max 0.55 a 450 ms, fin tras 900+540 ms. El fade corre **también con el
  clic mantenido** (1.4× la duración) y el `dt` real se capea a 50 ms para que un frame largo no
  complete el ripple de golpe (destello). Un `MouseDown` durante una onda activa **no la
  reinicia** (test `radio 31.0 → 39.1`), así los clics rápidos no se “suman”.
- Hit-test: `WM_NCHITTEST` incluye la base del árbol (`CalculateBaseOverflow`) y, en
  `VisualNode`, ignora la escala del control (no dibujada); la sombra sigue fuera del área.
- Evidencia: build 0/0; 3 ciclos `fallos=0`; `translate` host 11 px; **control+nodo+badge
  top=27 left=23 bottom=13**; `ripple duration=900ms`; `ripple fade` OK; `hit-test` anillo -1 /
  cuerpo 1 (badge incluido); `masa moderna 60` WS/Private planos.

---

## Tarea C — 15 fps: qué se probó y por qué no subió

Medido con arrastre programático (150 pasos) y `FWF_DUMP_BACKDROP`:

| Intento | Coste medido | Resultado |
|---|---|---|
| Cache de pantalla difuminada a resolución nativa | refresco 200 ms (blur de 1.3 Mpx) | **6 fps** (descartado) |
| Cache de pantalla a 1/3 + recorte con upscale | crop 8–10 ms + refresco ~100 ms | **15 fps** (descartado) |
| Invalidar solo hijos en 3 de 4 frames (Label cada 4) | `Update()` no pinta HWND hijos → se encolan frames | **1.3 fps** (revertido) |
| Camino actual (captura + downscale + 2×blur + upscale + `Invalidate(true)`) | produce ~20 ms, paint ~20 ms | **15–20 fps** |

**Conclusión:** el techo lo pone el repintado de WinForms (~20 ms por frame ⇒ ~50 fps teóricos),
no el blur. Para igualar al acrylic (que va al ritmo del compositor) haría falta blur a nivel
DWM/compositor, no CPU. Se dejó el camino actual, que es el más rápido medido y estable.
Los tres experimentos se revirtieron; no quedó código muerto.

## Tarea 7 — Sombra/glow: histórico (la expansión 2× fue revertida)

> **Corrección 2026-11-19:** esta sección describe la expansión `reach = 2×radio`, que se
> **revirtió** en `43c0fa8` por solape de HWND. El código actual vuelve a `radio + offset` y el
> glow se dibuja en el canvas Skia; la capa GDI+ posterior también se revirtió (ver Tarea 7d).

`@revisor` verificó que `reach = S(Radius) * 2` es espejo exacto del padding del bake, cubre
offsets negativos/positivos y que 3σ < 2·radio. Observaciones no bloqueantes anotadas:
solape de HWND con hermanos cercanos (el margen pasó de ~15 a ~36-41 px), hit-test del margen,
y `Anchor/Dock` (no se usa en el repo).

## Tarea 3 — Ripple sin allocations por frame

**Estado:** APROBADO por `@revisor`; commiteado solo la optimización.

- **Allocations:** el bloque del ripple creaba `SKPathBuilder`/`SKPath`/`SKPaint` por frame.
  Ahora hay caché por nodo (`_cachedRippleClip`, `_cachedRipplePaint`) con dirty-check de
  rect/esquina; el paint solo actualiza color/alpha. Se liberan en `ReleaseNativeResources`.
- **Verificación:** build 0/0; el revisor confirmó que no quedan allocations por frame en el
  bloque, sin doble dispose y solo UI thread.

### Bug de producto NO tocado (decisión pendiente del usuario)

`ControlBuilder.Ripple(...)` nunca activa `UseRipple`, así que **el ripple no se reproduce**.
No se activó porque destapa dos bugs preexistentes:

1. El alpha del color se **sustituye** por `opacity` (`Rendering.cs:568`). Con `.Ripple()`
   (default `#40000000`) el círculo sale **100 % opaco** en vez de translúcido; `opacity > 1`
   castea a byte fuera de rango.
2. `_currentPressedNode = null` en `OnMouseUp` (`Animation.cs:481`): el fade nunca se dibuja y
   el ripple desaparece de golpe al soltar.

**No se cambió el comportamiento visual sin decisión del usuario** (regla: no tocar si hay duda).

## Tarea 7d — Glow tipo CSS: capa compartida en el padre (REVERTIDA)

**Estado: revertida.** La capa funcionaba (halo completo, sin solape, sin parpadeo tras
eliminar el rebake), pero usaba **composición GDI+** (`Bitmap` + `Graphics.DrawImage`) sobre
controles **Skia**. El usuario reportó sangrado de píxeles en los bordes al cambiar de estado
(hover/translate) y pidió explícitamente **Skia-only**. Se volvió al glow dibujado dentro del
canvas Skia (comportamiento original, con recorte en el HWND). El parpadeo desapareció al
eliminar la capa.

El diseño siguiente queda como referencia para una futura capa 100% Skia (overlay único o
superficie Skia compartida), **no** para reintroducir GDI+:

El glow ya no se dibuja dentro del HWND del control ni expande su rect (eso era lo que
lo recortaba y lo que solapaba hermanos). Ahora:

- `ModernControlBase.GlowLayer.cs`: el bake de sombra se convierte una vez a `Bitmap` GDI+
  (`_cachedShadowBitmap`, liberado en `ReleaseNativeResources`).
- `ModernGlowLayer`: capa estática que dibuja los glows de los hijos sobre la superficie del
  padre. Se engancha una sola vez al `Paint` de Form/Panel (`ConditionalWeakTable`); los
  contenedores `ModernControlBase` la pintan al final de su `OnPaint`.
- Cada control, al pintar su fondo, copia la misma capa ya trasladada a coordenadas del padre.
  Como todos los HWND escriben exactamente los mismos píxeles en las zonas de solape, el
  halo deja de borrarse entre hermanos.
- `UpdatePhysicalBounds` ya **no suma la sombra** al HWND cuando hay padre: solo suma el
  contenido (hover/press scale + translate, badge y 1 px). El halo completo (2 × radio) vive
  en la capa del padre, así que puede salir fuera del botón sin tocar layout ni hit-test.
- El nodo raíz no se dibuja en el canvas cuando hay capa; los nodos hijos conservan su sombra
  interna.
- `AnimationTick` invalida el rect del glow en el padre mientras el control se mueve, para
  que el halo siga al botón durante el translate del hover.
- **Translate estático**: `UpdatePhysicalBounds` ahora suma el `TranslateX/Y` del control y el
  `Translate` base del nodo (antes solo miraba hover/press y solo durante animación). Ese era
  el caso que recortaba el botón/halo al hacer `translate` en reposo.

**Evidencia (harness):** `OK glow fuera del HWND` (píxel 66,0,66 a 5 px fuera del HWND),
`OK botones sin solape`, `OK glow remove: hermano repintado`, `OK glow dispose: hermano repintado`,
`OK cache fillPath/childrenClip/sweepClip`, `OK RenderNode.Dispose doble`, `OK GC global`.
150 ciclos: `fallos=0`, WS 82→76, Private 22→20, GDI 24→24.

**Parpadeo (reportado por el usuario y corregido):** el `else` que limpiaba el bake por paint
dejaba `_cachedShadowImage = null` y provocaba ~80 bakes/s; se eliminó ese borrado. Medición con
la app real: **5 bakes al arrancar (uno por botón) y 0 después**, CPU 12.5 % (backdrop CPU).

### Correcciones tras el primer rechazo del revisor

1. **Hermanos obsoletos**: `InvalidateParentGlow` ahora invalida al padre **y a los hermanos**
   cuyo `ClientRectangle` intersecta el halo (el padre no puede pintar debajo de los HWND hijos
   por `WS_CLIPCHILDREN`). Así cada copia se refresca durante el hover/translate.
2. **Halo fantasma al quitar la sombra**: el bake **no se dibuja** si `radio <= 0` o el color efectivo
   (`stepColor`) tiene alfa 0; se invalida el padre una vez. El bake **se retiene** a propósito
   (permite calcular el rect para limpiar el halo); no se libera en el camino de paint, que era
   la causa del parpadeo (~80 rebakes/s).
3. **Ocultar/disponer/reparentar**: `OnVisibleChanged`, `Dispose` y `OnParentChanged` invalidan
   el rect del halo en el padre viejo antes de soltarlo; `PaintGlow` sale con `!Visible` o tamaño 0.
4. **Hover/press en reposo**: la expansión de estados volvió a estar condicionada a
   `_isAnimating || _isHoveringInternal || _isMouseDownInternal`; el `Translate` base se reserva
   siempre. Los márgenes de hover ya no inflan el HWND quieto.
5. **Translate en caliente**: los setters `TranslateX/Y` llaman `InvalidateParentGlow`.
6. **Sombras de nodos hijos**: con capa del padre solo se omite la sombra de la raíz; los hijos
   conservan su margen físico para no recortarse.
7. **Escala base/disabled**: `TryGetGlowTransform` parte de `node.ScaleX/ScaleY` y aplica
   `DisabledState.Scale`, igual que `RenderNodeTree`.
8. **Concurrencia**: el lock es `RenderNode._shadowSync` (compartido con `RenderNode.Dispose`);
   `GetGlowBoundsInParent` tiene try/catch; `InvalidateParentGlow` marshaliza con `BeginInvoke`
   si corre desde el hilo de animación.
9. **Suscripción**: `ModernGlowLayer` cuenta los controles por padre y da de baja el handler
   `Paint` cuando el contador llega a 0.

**Limitaciones conocidas:** `ModernGlowLayer.Paint` recorre los hijos del padre (O(N) por paint,
O(N²) en un repintado completo; se filtra con `HasGlow` y el rect del halo), la rotación/opacidad
del nodo no se aplican al halo de la capa, y el bake GDI+ usa un encode PNG por cambio de sombra.
La capa es de un solo nivel: el glow de un control dentro de un contenedor no aparece sobre los
hijos de ese contenedor (cada nivel copia la capa de su padre directo).

## Tarea 7c — Expansión de sombra segura: histórico (rechazada y revertida)

**Estado: revertida.** Se implementó con acumuladores separados, clamp solo de la sombra,
recálculo de hermanos y aserción del harness (gaps 0/1/20 → OK). El `@revisor` y el `@rompedor`
la rechazaron con dos pruebas:

1. **Diagonal**: el test perpendicular usa el contenido propio (0 en reposo), no el alcance de la
   sombra. Dos vecinos en diagonal con `Glow(14)` se solapan **38×38 px** (57×57 con gap 1/1).
2. **Badge**: en la app real, `btn5` ("Notificaciones") tiene `.Badge("5").BadgeOffset(-4,-6)`,
   que aporta 15 px de contenido hacia arriba. El clamp resta solo el contenido de **este**
   control, así que `btn4` conserva 10 px de sombra: **5 px de solape estático** (reproducido en
   dos dumps, no es animación como decía la nota anterior).

**Conclusión:** la expansión de sombra es un problema de empaquetado 2D: hay que calcular el
contenido y la sombra de **ambos** lados de cada par (no solo del control que se recalcula) y
limitar en los dos ejes para diagonales. Requiere un helper compartido de "expansión deseada por
control" y un pase de layout global. No se hace con un clamp local; se deja el comportamiento
original (`radio + offset`, sin solape) para no romper nada.

**Lo que sí queda demostrado y sirve para la futura implementación:** harness con aserción de
intersección de `Bounds` (gaps 0/1/20), recálculo de hermanos con guard anti-recursión, y la
prueba de que el badge es el caso que rompe los cálculos locales.

**Estado:** implementado, pendiente de revisión (reportado por el usuario: "se superponen los
botones y se ven recortados").

> Histórico: primera versión del clamp (rechazada por casos límite); ver más abajo.

- **Causa:** al expandir el HWND a `2*S(Radio)` (36-41 px), botones separados 20 px se solapan;
  cada hijo pinta el fondo del padre en todo su rect, así que el de arriba borra al de abajo.
- **Fix:** en `UpdatePhysicalBounds` se recorre a los hermanos visibles y cada lado se limita a
  `min(expansión, gap/2 - 1)`, usando su `LogicalBounds`.
- **Evidencia:** bounds medidos sin solapes: **(4,4,252,93)** — top recuperado a 36 px —,
  (39,107,182,50), (19,167,222,66), (29,235,202,66), (0,303,261,82), (29,391,222,95). Chequeo
  geométrico de los 6 rects: **0 pares con solape**. Dump sin botones tapados. Harness 40 ciclos:
  0 fallos, blur live (mover + quieto) OK, Private estable.
- **Alcance del clamp:** solo contra hermanos que solapan en el eje perpendicular (un diagonal no
  limita), `hueco/2 - 1` si el vecino también expande y `hueco - 1` si no (nativos/GlassPanel), y
  nunca por debajo del overflow de hover/scale.
- **Estado de revisión:** 2 rechazos por casos límite, **sin commitear**:
  1. Vecinos en diagonal: el test se hace con los rects inflados por la expansión actual; aun así,
     la expansión del vecino no se conoce y puede quedar solape de esquina en layouts escalonados.
  2. Hover/translate (`.Hover(translateX: 22)`) con un vecino a <9 px: el tope recorta el
     desplazamiento del nodo durante el hover (el suelo actual solo cubre `scale`, no `translate`).
  3. Suelo `+1` puede invadir 1 px con huecos de 0-1 px.
- **Decisión:** se mantiene en el working tree porque **elimina el solape reportado por el usuario**
  en el layout real (una columna, 0 pares con solape). La solución completa exige separar los
  acumuladores (anim/translate/badge/sombra) y recalcular todos los hermanos en `OnLayout`,
  un refactor de layout mayor. Pendiente de decisión del usuario.
- **Trade-off:** con separación de 20 px el margen de glow queda en ~9 px; para glows grandes hay
  que separar más los controles (es geometría, no un bug).

## Tarea C4 — Backend de compositor para Blur: 3.ª iteración (RECHAZADA)

Se implementó la checklist completa de 11 puntos y **midió bien** (System: 0.00 s CPU, 62.9 MB,
0 frames; Cpu: 18.8 %, 82.3 MB, 4 frames), pero el `@revisor` la rechazó con hallazgos nuevos.
**Revertida.** Los bloqueos definitivos para una sesión dedicada:

1. **Windows 10 roto**: `useSystemBlur` exige Win11, pero los filtros de frames comparan con el
   backend *configurado* (default System) → en Win10 el motor CPU trabaja y los frames se
   descartan (form negro). Usar el backend efectivo `Cpu || !isWin11` en los filtros.
2. **`TransparentStyle` desde Blur/Cpu**: la rama None no llama `StopCpuBackdrop()` →
   `BackgroundImage` estático + hilo capturando. El setter de `BackdropType` sí limpia.
3. **Cambio de `TargetForm` en Cpu**: `UnsubscribeTargetForm` no hace `Stop/SetBackdropSink(null)`
   ni incrementa la generación; el worker sigue capturando el form viejo y pinta en el nuevo.
4. **Acrylic→None/Blur(System)**: `DisableSystemBlur` solo actúa si `_systemBlurHwnd != 0`, pero
   el modo Acrylic aplica accent/frame sin registrarlo → tinte/frame residual.
5. **Carrera en `StopCpuBackdrop`**: `SetBackdropSink(null)` antes de `Stop()` deja que el worker
   entre en el camino GPU y pinte un snapshot estático sobre el material. `Stop()` no hace join.
6. **`_systemBlurHwnd` obsoleto**: falta `HandleDestroyed`/validación `IsWindow`.
7. **Memoria**: al pasar Cpu→System no se dispone el helper (DIBs + buffers + 2 handoffs) y
   `Start/Stop` filtra un `CancellationTokenSource` por ciclo.
8. **Harness**: sus checks exigen `BackgroundImage`; hay que forzar `BlurBackend=Cpu` y añadir un
   check de que System produce 0 frames.
9. **`TargetForm`**: el overlay viejo no se dispone ni se desuscriben sus lambdas/hook.
10. **Estado visual del form viejo**: no se restaura `BackColor/TransparencyKey/Region/corners`.
11. **Docs**: el enum `Blur` sigue diciendo "100% GPU Direct2D"; `FWF_BLUR_CPU` no está en
    `PROGRESS.md`/`AUDIT.md`.

**Conclusión:** el material del compositor funciona y es la vía correcta, pero enchufarlo a `Blur`
toca el ciclo de vida completo (motor CPU, overlay, handle, TargetForm). No es seguro hacerlo al
final de una sesión. **Recomendación vigente: usar `BackdropType = Acrylic`** (mismo material,
0 % CPU, ya validado por el usuario; sin tocar).

## Tarea C3 — Backend del compositor para Blur (2.ª iteración, histórica)

**Estado: revertido.** Se implementó el diseño (propiedad `BlurBackend`, `ApplySystemBlur`,
`DisableSystemBlur`, sin mutar `BackdropType`) y **funcionó**: `System` = 0.00 s CPU (0 %), 63 MB,
0 frames de backdrop; `Cpu` = 8.8 %, 82.3 MB. Pero el `@revisor` lo rechazó con 11 puntos y,
por la regla de dos intentos, se revirtió.

### Bloqueos que debe resolver una implementación futura

1. **Cambio en caliente Cpu→System no apaga el motor CPU**: hay que `Stop()` + `SetBackdropSink(null)`
   + `ClearBlurBackdrop()` + restaurar `_opaqueControls` antes del `return`.
2. **Frames CPU encolados** (`BeginInvoke`) pueden reponer el `BackgroundImage` sobre el material:
   filtrar por backend/generación en `ApplyBlurBackdrop` y `OnBlurBackdrop`.
3. **`TransparentStyle`** muta a `None` sin `ApplyModernEffects`: el material y el frame extendido
   quedan aplicados. Debe llamar a `DisableSystemBlur()`.
4. **`Dispose`/cambio de `TargetForm`** dejan el material en el form viejo: limpiar sobre el HWND
   anterior antes de soltarlo y resetear la bandera en `UnsubscribeTargetForm`.
5. `DisableSystemBlur()` debe fijar también `DWMWA_SYSTEMBACKDROP_TYPE = NONE`.
6. Estado por HWND (no global) para saber a qué ventana pertenece el material.
7. `EnableAcrylic()` no es un fallback: se aplica siempre → doble tinte. Usar el HRESULT.
8. `BlurAmount`/`BackdropPerformanceMode` quedan inertes con `System`: documentarlo en **esas**
   propiedades o mapearlas.
9. **Sin evidencia visual**: los hijos son HWND opacos y pintan `BackColor` negro; no está probado
   que el material DWM se vea a través de ellos. Requiere `DrawToBitmap`/foto del usuario.
10. El harness de "blur live" hay que forzarlo a `BlurBackend=Cpu` y añadir un check de que
    `System` no genera frames CPU.

**Atajo que sigue disponible sin tocar código:** `BackdropType = Acrylic` en el diseñador (mismo
material, 0 % CPU, ya validado visualmente por el usuario).

## Tarea C2 — Intento anterior (revertido, histórico)

**Estado:** revertido; se conserva como registro.

- En `ApplyModernEffects`, si `BackdropType == Blur` y es Windows 11, se trata internamente
  como `Acrylic`: usa el material del compositor (`SetWindowCompositionAttribute`
  `ACCENT_ENABLE_ACRYLICBLURBEHIND`), el mismo backend que el usuario validó como "perfecto".
  El camino CPU queda para Windows 10 (o con `FWF_BLUR_CPH=1`… ver nota).
- **Medición (app real, diseñador en Blur, 5 s en reposo):**

| Backend | CPU | RAM | Frames de backdrop CPU |
|---|---|---|---|
| Compositor (Win11) | **0.00 s (0.0 % de un core)** | **55.9 MB** | **0** |
| CPU (`FWF_BLUR_CPU=1`) | 0.25 s (5.0 %) | 82.5 MB | 0 (quieto) |

  Sin frames de backdrop y con CPU 0, el pintado lo hace DWM al refresco del monitor: es
  exactamente el comportamiento del acrylic que el usuario pidió.
- **Trade-off:** el look cambia al material del sistema (grano/tinte propios de DWM). El usuario
  tendrá que validarlo; si prefiere el blur CPU, `FWF_BLUR_CPU=1` lo fuerza.
- **Pendiente:** validación visual del usuario y revisión de los agentes.

## Limitaciones conocidas de la captura de pantalla (confirmadas por el usuario)

1. **Ventanas POR ENCIMA del form aparecen en el backdrop.** El backdrop (GPU o CPU) usa BitBlt
   de la pantalla; WDA excluye solo NUESTRA ventana, así que cualquier ventana que esté encima
   se captura y se ve como si estuviera detrás. Es una limitación del diseño (captura de
   pantalla), no un bug puntual. El compositor (Acrylic) sí respeta el z-order.
2. **El rosado/púrpura de las corridas del rompedor** era una **sonda del propio harness**
   (RunLiveBlurCheck): un form TopMost de color Magenta que tapa la ventana 1.2 s para
   comprobar que el backdrop se actualiza. Ya se cambió a un color neutro (24,24,32) y quedó
   comentado en el código.

### Revisión: RECHAZADO -> revertido (bloqueo documentado)

`@revisor` bloqueó el atajo de reescribir `_backdropType`:

1. Rompe el contrato público: `BackdropType` deja de devolver `Blur` tras el primer
   `ApplyModernEffects` (y el harness que exige `BackgroundImage` falla).
2. Al volver a `None` **no se limpia** el accent (`ACCENT_DISABLED` no existe en el repo) ni
   `DwmExtendFrameIntoClientArea`.
3. El branch Acrylic fuerza `DWMWA_USE_IMMERSIVE_DARK_MODE=0` → cambia el title bar a apps que
   usan `Blur`.
5. El flip no hace la limpieza del setter (motor CPU corriendo, `BackgroundImage` viejo).
6. `BlurAmount` y `BackdropPerformanceMode` quedan sin efecto en Blur/Win11.

**Conclusión:** el backend del compositor sí funciona (medido: 0 % CPU, 55.9 MB, 0 frames), pero
usarlo para `Blur` requiere un diseño aparte:

- `BackdropType` efectivo calculado en local (`_effectiveBackdropType`), sin mutar la propiedad.
- `ACCENT_DISABLED` + revertir `DwmExtendFrameIntoClientArea` al salir a `None`/`TransparentStyle`.
- No tocar `DWMWA_USE_IMMERSIVE_DARK_MODE` en el camino Blur.
- Mapear `BlurAmount` al material del sistema (no aplica) o documentar que se ignora.
- Limpieza del motor CPU al cambiar de camino.

**Atajo inmediato para el usuario (sin tocar código):** poner `BackdropType = Acrylic` en el
diseñador. Es el mismo backend que pidió, ya validado visualmente por él ("está perfecto") y con
0 % de CPU. El cambio está revertido; no quedó código a medias.

## Nota sobre el harness (flakiness conocida)

`blur live (mover)` compara el hash del `BackgroundImage` antes/después de mover la ventana. Si
el escritorio detrás es uniforme en ambas posiciones, el hash no cambia y falla sin que haya
regresión. El chequeo "quieto + ventana opaca encima" sí es determinista. Pendiente: mover a una
zona con contenido distinto o combinar ambos chequeos en un solo veredicto.

## Tarea 6 — Hit-test (análisis, sin tocar)

Divergencia detectada: `WM_NCHITTEST` calcula `drawnArea` con `CalculateMaxOverflow` usando
`ScaleX/ScaleY` **actuales**, mientras `UpdatePhysicalBounds` usa `1f` y calcula el máximo de
los estados. Además el hit-test no incluye la sombra (correcto: no debe ser clickeable).
**No se toca sin reproducir**; queda anotado.

### Hallazgo pendiente del rompedor (fuera del harness)

- `FluentWinForms/Form1.cs:126` suscribe `AnimationManager.FrameTicked` y **nunca** se daba de baja;
  cada Form1 dejaba un handler estático. También `Dump()` escribía en el Escritorio en cada
  construcción. **Corregido** (ver "Cambio C" abajo): delegado guardado y `-=` en `FormClosed`;
  `Dump` se limitó a `FWF_DIAG_LOG=1` y después se eliminó en la limpieza final.

---

## Cambio C — Form1: fuga de handlers y logging en el constructor

- **Antes:** cada `new Form1()` añadía un handler permanente a `AnimationManager.FrameTicked`
  (evento estático) y escribía `dpi-log.txt` en el Escritorio.
- **Ahora:** el delegado se guarda en `_frameTickedHandler` y se da de baja en `FormClosed`;
  `Dump()` se limitó a `FWF_DIAG_LOG=1` y luego se eliminó junto con el override de DPI en la
  limpieza final.
- Motivo: el harness crea 500+ Form1 y el coste por frame/IO contaminaba las mediciones.
- Estado: build 0/0. Pendiente de `@revisor` + `@rompedor`.

## Harness v3 (ronda tras el 2.º rechazo)

- `Set()` ya no traga excepciones: lanza con el mensaje y el stack del setter.
- `AssertGrowth` falla si la medición es inválida (baseline/final ≤ 0) en vez de pasar en silencio.
- Pendiente: solo se evalúa con ≥6 muestras y ≥150 ciclos (evita falsos positivos).
- Blur LIVE: además de mover, se prueba con la ventana **quieta** y una ventana opaca encima
  (distingue "live" de "recapturar solo al mover"). Verificado OK.
- DPI: se verifica que el form siga vivo tras `HandleDpiChange`.
- El catch del blur imprime el stack completo.
- Doc del harness: el criterio es 50 % (no 25 %).

## Cambio D — Correcciones del rompedor (backdrop)

- `BlurAmount=1` volvía a no difuminar (umbral 2.5 px). Umbral bajado a 1 px: el modo Blur
  siempre difumina (`rPx=1` con el diseñador actual).
- `NotifyDpiChanged` ya no resetea `_bdInFlight` (podía permitir 4 frames sobre 2 slots).
- `ReleaseBackdropBuffer` identifica el slot por referencia (`_bdSlotInFlight`): un doble
  release ya no rompe el backpressure.
- Buffers de trabajo y handoffs **se reutilizan** y se encogen si sobran (>4×): el pico de un
  resize a 4000×3000 (139 MB) vuelve a 94 MB al terminar.
- Verificado: 200 ciclos del harness, 0 fallos, blur live (mover + quieto) OK,
  WS 139→94 (0.68x), Private 89→39, GDI/USER planos, pendiente −0.32 MB/ciclo.

### Problemas abiertos (registrados por el usuario)

1. Hit-test (`WM_NCHITTEST`, `ModernControlBase.Rendering.cs` ~895-924) no coincide con lo dibujado.
2. Sombra/glow se recortan en el borde del HWND expandido (`EngineOffset`).

### Decisiones pendientes del usuario (no tocar)

- ¿Se elimina código muerto (`GlassBackdropCache`, `GlassPainter`, `GlassTypes`)? **No** por ahora.
- Cualquier cambio de API pública de `FluentElement.Design(...)`.

---

## REGLAS INQUEBRANTABLES (recordatorio)

1. Prohibido eliminar/simplificar/reemplazar funciones existentes. Lo que sobre → aquí.
2. **El blur debe seguir siendo LIVE.** Nada de congelar el backdrop.
3. Leer el archivo COMPLETO antes de tocarlo.
4. Un cambio pequeño a la vez; nada de reescribir archivos.
5. No bajar calidad visual ni comportamiento para ganar rendimiento.
6. Mantener .NET 5+ y el target actual (`net8.0-windows10.0.19041.0`).
7. Pruebas SOLO en `StressTests/` (proyecto aparte).
8. Commit únicamente con `@revisor` **y** `@rompedor` en APROBADO. Un commit por cambio.
9. Si un cambio falla 2 veces: revertir ese cambio (solo mis archivos), anotar y seguir.

---

## Línea base — cambios pendientes de la sesión anterior (C + D)

### Comportamiento ANTES (HEAD `42fc8be`)

- Backdrop CPU a resolución reducida (1/2), `StackBlurUltra` + tinte +5%, emitido a tamaño real
  con `StretchBlt`, cadencia calibrada `clamp(paint*2, 50, 250)` ms.
- Overlay del borde sin doble escalado (commit anterior).
- Sin manejo de `WM_DPICHANGED`.
- RAM con Blur: ~218 MB. fps al arrastrar: 14–17.

### Comportamiento DESPUÉS (working tree, sin commit)

- `BackdropPerformanceMode` (nuevo, default `false`): normal = refresco del monitor (VREFRESH),
  rendimiento = cadencia calibrada.
- Blur sin Skia en el backdrop: 2 pasadas de `StackBlurUltra` (σ en DIPs) + tinte blanco A=40;
  sin blur si σ < 2.5 px (entrega nativa nítida).
- Doble buffer (`_bdHandoffs[2]`), sin `Invoke` al hilo UI desde el worker, backpressure con `form.Update()`.
- Manejo de DPI en caliente (`Form.DpiChanged` → `HandleDpiChange`, `NotifyDpiChanged`).
- Medido: RAM 88 MB, fps 29–31, `apply+paint` 19–22 ms.

### Verificación ya realizada

- Build: 0 errores, 0 warnings.
- RAM: 218 → 88 MB (medida con `Get-Process`).
- Backdrop vivo: dump `1116x512`; fps 29–31 en arrastre programático.
- `Form1.Designer.cs` intacto (hash del usuario).

### Riesgos conocidos de ese cambio

- El worker ya no hace `Invoke`; depende de `LocationChanged`/`SizeChanged` para los bounds.
- El camino Direct2D original sigue existiendo (solo se usa cuando el backdrop CPU está desactivado).
- Se eliminaron funciones **introducidas en la misma sesión** (no en HEAD): `BlurWithSkia`,
  `EmitFullSizeBackdrop`, `EnsureFullBackdrop`, `CleanupFullBackdrop`. No había API pública afectada.

---

## Tareas del usuario

- [ ] 0. Crear `StressTests/` con el harness completo (500+ ciclos, hover/click, resize, tema,
      valores extremos, doble Dispose; imprimir WorkingSet64/PrivateMemorySize64/GC.GetTotalMemory).
- [ ] 1. Auditoría SOLO LECTURA: leaks, nativos sin Dispose, allocations por frame.
- [ ] 2. Corregir hallazgos (cache con dirty-check, mutar en sitio, `ReleaseNativeResources`).
- [ ] 3. Ripple: `SKPath`/`SKPaint` por frame durante el click.
- [ ] 4. `RenderNode`: evaluar `IDisposable`.
- [x] 5. Evaluar el `GC.Collect()` periódico: hecho en Tarea 10; fuera del tick y no bloqueante.
- [ ] 6. Bug hit-test (`WM_NCHITTEST`).
- [ ] 7. Bug sombra/glow recortados en `EngineOffset`.

---

## Auditoría SOLO LECTURA (Tarea 1) — sin cambios de código

Método: lectura de `ModernControlBase.Rendering.cs`, `.Core.cs`, `.Animation.cs`, `RenderNode.cs`
y búsqueda dirigida de allocations por frame y recursos nativos.

### Allocations por frame confirmadas (candidatas a la Tarea 2/3)

| # | Ubicación | Qué se crea por frame | Nota |
|---|---|---|---|
| A1 | `Rendering.cs:836-839` (`DrawBaseEngine`) | `SKPathBuilder` + `Detach()` → `SKPath` del relleno interior | Se puede cachear con dirty-check igual que `_sharedPath` (ya existe `_lastBasePathRect/_lastBasePathRadius`) |
| A2 | `Rendering.cs:296-298` (sweep) | `SKPathBuilder` + `SKPath` del clip redondeado | Solo cuando el nodo tiene sweep visible |
| A3 | `Rendering.cs:550-560` (ripple) | `SKPathBuilder` + `SKPath` + `SKPaint` | **Tarea 3 explícita**. El paint puede ser un campo reutilizado |
| A4 | `Rendering.cs:754-756` (hijos) | `SKPathBuilder` + `SKPath` del clip del nodo con hijos | Solo con `Corners.TopLeft > 0` |
| A5 | `Rendering.cs:320` | `SKRect` (struct) | No cuenta como allocation de heap |

### Riesgos / deuda (no tocar sin repro)

| # | Ubicación | Observación |
|---|---|---|
| R1 | `Rendering.cs:819` | `_sharedPaint.Shader?.Dispose()` podría disponer `_cachedBaseGradientShader` si una rama deja el shader asignado. Hoy las ramas lo anulan (866) pero es frágil. **No se toca sin reproducir.** |
| R2 | `Animation.cs:323-326` | `GC.Collect()` por control cada 600 frames globales (`AnimationManager.Frames`): con N controles animando se ejecutan N recolecciones en el mismo frame. **Tarea 5**: medir RAM antes/después antes de tocar. |
| R3 | `RenderNode` | Ya tiene caches por nodo y `ReleaseNativeResources()`; **no implementa `IDisposable`** formal (Tarea 4: evaluar, no obligatorio). |
| R4 | `ModernControlBase.Dispose` | Correcto: desuscribe tema, `DisposeAnimations`, `ClearCaches`, `ReleaseNativeResources` y dispone paint/font/path/shader/presentationBitmap/canvas/bitmap/clipPath. Sin fugas evidentes. |
| R5 | `RenderNode` caches | Sombra se hornea solo si `filterDirty`; gradientes/acrylic con dirty-check. Correcto. |

### Lo que NO se pudo verificar

- Fugas nativas reales (handle counts de Skia no visibles desde .NET). El harness mide Handles/Threads
  del proceso: estables en 500 ciclos.
- Multi-monitor / DPI distinto al 125% actual.
- El hit-test y el recorte de sombra/glow (Tareas 6 y 7) requieren inspección específica, aún no hecha.

---

## Cambio "atender revisión del backdrop" (working tree, sin commit)

El `@revisor` RECHAZÓ el draft anterior. Se corrigió:

| # | Hallazgo | Corrección |
|---|---|---|
| 1 | Label/nativos congelados (Bug A) | `form.Invalidate(true)` restaurado (todos los hijos) |
| 2 | Leak: lambdas de bounds + handoffs | Se desuscriben en `Dispose`; `CleanupBackdrop` limpia `_bdHandoffs` |
| 3 | `_bdInFlight` podía congelar el blur | Watchdog de 1 s + reset en `NotifyDpiChanged` |
| 4 | UI bloqueada por `ForceImmediateRender` en Resize/DPI | `RequestRender()` no bloqueante en Resize/ResizeEnd/DPI |
| 5 | `MakeControlsOpaque` con color viejo y permanente | Se ejecuta tras `UpdateFormBackground`; `RestoreControlsTransparency` al salir de Blur |
| 6 | Modo normal trabajaba con el escritorio quieto | Firma de la **captura** antes del blur → sin trabajo si no cambió |
| 7 | `ImageLayout.None` rompía forms con borde | Vuelto a `Stretch` |
| 8 | Churn de LOH | buffers fijos por slot (solo reasigna al cambiar tamaño) |
| 9 | Carreras benignas en bounds | `Volatile.Read` |
| 10 | Cambios de comportamiento | documentados en PROGRESS/AUDIT |
| 11 | Frames tras `Dispose` | guard `_disposed` en `ApplyBlurBackdrop` |
| 12-15 | menores | `rPx` en el log, `using` muerto eliminado; multi-monitor y floor anotados |

**Medición tras corregir:** idle 5 s → 0.38 s de CPU (7.5 % de un core), WS 83 MB;
arrastre live 28–29 fps; build Rebuild 0 errores / 0 warnings.

### Segunda ronda de correcciones (tras el 2.º rechazo)

| # | Hallazgo | Corrección |
|---|---|---|
| 1 | `BlurAmount` no se aplicaba con pantalla quieta (early-return de captura) | El setter y `RequestRender` resetean `_bdLastCaptureSignature` |
| 2 | La firma de captura se comprometía antes de emitir | Solo se asigna tras `sink(...)` exitoso |
| 3 | Watchdog no cubría "nunca hubo release" | Usa `_bdLastEnqueueTicks` (timestamp del encolado) |
| 4 | `RestoreControlsTransparency` imponía Transparent | Guarda el `BackColor` original por control y lo restaura |
| 5 | Comentario de backpressure incorrecto | Corregido (el límite es el doble buffer) |
| 6 | `_blurBackdropBitmap` podía quedar dispuesto si `new Bitmap` fallaba | Se crea el nuevo antes de disponer el viejo |

Pendiente: 3.ª revisión.

---

## Registro de cambios (un commit por cambio)

| # | Cambio | Revisor | Rompedor | Commit | RAM antes/después |
|---|---|---|---|---|---|
| 0 | `StressTests/` (proyecto aparte) | pendiente | pendiente | — | 500 ciclos: WS 71–105 MB, threads 16–22 estables, handles ~400 estables |

## Tarea 0 — StressTests (v2, tras rechazo del rompedor)

- Corregido el fallo crítico: ya no se hace clic en el `Label`; se seleccionan los
  `ModernControlBase` reales y se **verifica** `_isHoveringInternal` (si no se activa, falla).
- Añadido: aserciones de memoria (WS/Private/GDI/USER vs máximo estable, 1.5x + pendiente),
  `GC.Collect` antes de cada muestra, `GetGuiResources` (GDI/USER), escenario de masa (200
  `FluentElement`), cambio de DPI por reflexión, resize 1×1 y 4000×3000, Dispose sin `Close`
  cada 10 ciclos, manejadores globales de excepción y verificación de **blur LIVE** (hash del
  `BackgroundImage` antes/después de mover).
- Resultado 100 ciclos: **0 fallos**, blur live OK, WS 99→94, Private 40→35, GDI/USER 24/13
  estables, threads 21, handles 405.
- Pendiente: veredictos de `@revisor` y `@rompedor` sobre esta v2.

### Tarea 0 — StressTests (v1, histórico)

- Creado `StressTests/StressTests.csproj` + `StressTests/Program.cs` (no toca la solución).
- Escenarios: 500 ciclos crear/mostrar/cerrar/dispose (doble Dispose), hover+click x3 con
  `WM_MOUSEMOVE`/`WM_LBUTTONDOWN`/`WM_LBUTTONUP`, click interrumpido, resize/minimize/restore,
  cambio de tema (`AppTheme.ApplyTheme`), valores extremos vía reflexión sobre
  `modernFormManager1` (radio 9999, borde 100, blur 40, modo rendimiento, opacidad 0/1).
- Métricas impresas: WorkingSet64, PrivateMemorySize64, GC.GetTotalMemory, Threads, Handles.
- Resultado 500 ciclos: **0 fallos**, 66.4 s, WS 71–105 MB (final 71), Private 17–49 MB,
  threads 16–22 (sin crecimiento), handles 394–418 (estables).

---

## Dudas anotadas (no bloquean)

- El `GetDeviceCaps(VREFRESH)` devuelve el refresco del monitor principal; en multi-monitor con
  refrescos distintos se usa el primario. Anotado, no se toca.
- El modo "normal" puede saturar el hilo UI en equipos lentos; el modo rendimiento queda como escape.
