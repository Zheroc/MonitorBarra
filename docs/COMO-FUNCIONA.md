# Cómo funciona MonitorBarra

Windows 11 no ofrece ninguna forma oficial de añadir contenido propio a la barra de tareas. MonitorBarra no se integra en ella: es una ventana normal, sin bordes y transparente, colocada exactamente encima. Todo el programa son cuatro problemas resueltos por separado.

```
   hilo de fondo (cada segundo)                    hilo de la ventana
 ┌──────────────────────────────┐              ┌──────────────────────┐
 │ Sensors     CPU, RAM, GPU…   │   Snapshot   │ Overlay              │
 │ BarLocator  barra e Inicio   │ ───────────► │ pinta y se recoloca  │
 └──────────────────────────────┘              └──────────────────────┘
```

Los nombres entre comillas invertidas son clases de [`MonitorBarra.cs`](../MonitorBarra.cs).

## 1. Mantenerse encima de la barra

La barra de tareas es una ventana «siempre visible». Otra ventana «siempre visible» puede ponerse encima, pero en cuanto se pulsa la barra, Windows la vuelve a subir y tapa a la otra.

La solución habitual es reafirmar la posición con un temporizador, y parpadea. `Overlay` usa otra regla de Windows: **una ventana con dueño siempre queda por encima de su dueño**. Al crear la ventana se declara como dueño la barra de tareas (clase `Shell_TrayWnd`), aunque pertenezca a otro proceso, y Windows se encarga del resto.

Tiene dos consecuencias que el código asume:

- La regla tiene una excepción. Cuando el widget toma el foco (lo hace él mismo al abrir su menú), Windows sube la barra y la deja por delante. `Overlay.StayAboveTaskbar` lo comprueba en cada lectura y, si ha pasado, recoloca la ventana justo delante de la barra.
- Si el Explorador se reinicia, la barra se destruye y Windows destruye también la ventana del widget. `App.Apply` detecta que la barra ha cambiado y crea otra ventana.
- Una ventana con dueño en otro proceso comparte con él la cola de entrada. Si el hilo de la ventana se bloqueara, la barra podría dejar de responder. Por eso ninguna lectura se hace en ese hilo.

Dos estilos de ventana completan el efecto: `WS_EX_NOACTIVATE` (pulsarla no le quita el foco a lo que estés usando) y `WS_EX_TOOLWINDOW` (no aparece en Alt+Tab).

## 2. Saber dónde está el botón Inicio

Con la barra centrada, Inicio se mueve cada vez que se abre o se cierra una aplicación. No hay ninguna función que dé su posición, así que `BarLocator` la pregunta por **UI Automation**, la API de accesibilidad que usan los lectores de pantalla: la barra expone un elemento con identificador `StartButton` y otro `WidgetsButton`, cada uno con su rectángulo en pantalla.

- El borde derecho del widget se pega al borde izquierdo de Inicio.
- El hueco disponible va desde el botón de Widgets (si existe) hasta Inicio. Si no caben todas las columnas, se descartan las del final.
- Si junto a Inicio no cabe nada (barra alineada a la izquierda), se coloca junto a la bandeja del sistema.

Buscar un elemento dentro de la barra es lento (cientos de milisegundos); releer el rectángulo de uno ya localizado cuesta unos 3 ms. `BarLocator` busca una vez, guarda los elementos y solo repite la búsqueda si dejan de ser válidos.

La API se usa a través de unas declaraciones COM escritas a mano (`IUIAutomation`, `IUIAutomationElement`). Es la parte más frágil del código; el comentario `[IA-REVISAR]` que las acompaña explica por qué.

## 3. Leer los sensores

`Sensors` no usa ninguna librería externa: todo son llamadas directas al sistema.

| Dato | Llamada | Nota |
|---|---|---|
| CPU | `GetSystemTimes` | Tiempos acumulados de inactividad y de uso; el porcentaje sale de la diferencia entre dos lecturas. |
| RAM | `GlobalMemoryStatusEx` | Memoria física total y disponible. |
| GPU, VRAM, temperatura, vatios | `nvml.dll` | La librería que instala el driver de NVIDIA. Si no está, las columnas se ocultan. |
| Batería | `CallNtPowerInformation` | Da la potencia de carga o descarga en milivatios. Descargando, ese número es el consumo de todo el equipo. |

Además, `SHQueryUserNotificationState` dice si la sesión está bloqueada (el widget deja de leer) o si hay una aplicación a pantalla completa (el widget se oculta).

## 4. Pintar

La interfaz es WPF construido por código, sin XAML, para que todo el programa sea un único archivo compilable con el `csc.exe` que trae Windows.

- La ventana es transparente (`AllowsTransparency`). Solo se ve el panel que agrupa los indicadores: un rectángulo redondeado, translúcido y con borde. Las zonas totalmente transparentes dejan pasar los clics a la barra; el panel, al tener color, los recibe.
- Cada métrica es una `Column`: etiqueta, valor, barrita de nivel y su propio aviso emergente (un título y una tabla de concepto y valor). Todas miden 50 de ancho, así que el ancho de la ventana es «número de columnas × 50» más el margen del panel.
- La estructura y las medidas de `Column` son deliberadamente las mismas que en el widget hermano MonitorIA. No basta con que las medidas «equivalgan»: con una estructura distinta, el redondeo a píxeles dejaba el texto de un widget un píxel por debajo del otro.
- `Palette` elige colores según el tema de la barra (claro u oscuro), leído del registro. El panel es azulado y más claro que la barra; las medidas (radio, borde, márgenes) son las mismas que usa el widget hermano MonitorIA para que los dos grupos queden alineados.
- Las posiciones que da Windows están en píxeles físicos y WPF trabaja en unidades independientes de la escala; `Overlay.Place` divide por el factor de escala de la pantalla (1,25 al 125 %).

## 5. Recordar qué quiere ver el usuario

El menú del clic derecho tiene una casilla por indicador. `Overlay.AddPicks` las genera recorriendo la matriz de columnas, así que una columna nueva aparece en el menú sin escribir nada más.

- **Dos condiciones distintas.** Que una columna se pinte depende de dos cosas que no deben mezclarse: que haya dato (`Column.Active`, lo decide el programa: sin NVIDIA no hay GPU) y que el usuario la quiera (que no esté en la lista de ocultas).
- **Dónde se guarda.** `Prefs` escribe los nombres de las columnas ocultas, separados por comas, en `HKCU\Software\MonitorBarra`. Es el registro del propio usuario: no hace falta ser administrador y `Desinstalar.cmd` lo borra.
- **No dejar al usuario sin salida.** Si se desmarcaran todas las casillas, el widget desaparecería y con él el único sitio donde hacer clic derecho para recuperarlo. `LockLastPick` impide desmarcar la última, y `Place` muestra todo si lo guardado no dejara nada visible.
- **Efecto inmediato.** Al pulsar una casilla se recoloca la ventana con la última lectura, sin esperar al siguiente segundo.

## Cómo añadir una columna

Ejemplo: mostrar el porcentaje de batería.

1. **Dato.** `Snapshot` ya tiene `BatPct`. Para un dato nuevo, añade un campo ahí.
2. **Lectura.** Rellénalo en `Sensors.Fill`. Debe ser rápido: se ejecuta cada segundo. Mide su coste con `--bench`.
3. **Columna.** En `Overlay`, declara `readonly Column cBatPct = new Column("BAT %");` y añádela a la matriz `cols`. El orden de la matriz es el orden en pantalla, y las del final son las primeras en desaparecer si falta sitio.
4. **Valor.** En `Overlay.Update`, llama a `cBatPct.Set(texto, fracción, nivel, palette)` y pon `cBatPct.Active` a `false` cuando el dato no exista.
5. **Detalle.** En el mismo sitio, llama a `cBatPct.SetTip("Título", "Concepto", "valor", …)` para rellenar su aviso emergente. Revísalo con `--avisos`.

La casilla del menú para mostrarla u ocultarla se crea sola.

Recuerda que el código se compila como C# 5: sin `$"..."`, sin `?.` y sin `out var`.
