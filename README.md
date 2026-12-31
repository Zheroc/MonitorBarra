# MonitorBarra

Widget para la barra de tareas de Windows 11 que muestra el consumo del PC (CPU, RAM, GPU, VRAM, temperatura y vatios) justo a la izquierda del botón Inicio.

![MonitorBarra en la barra de tareas](docs/captura.png)

*En la captura, con la barra alineada a la izquierda: al no haber hueco junto a Inicio, el widget se coloca junto a la bandeja del sistema.*

> **Proyecto generado con IA y publicado como material formativo.**
> Todo el código lo escribió un asistente de IA (Claude, en Claude Code) a partir de una petición de una frase. Está probado en un único equipo y tiene partes sin probar, señaladas abajo y en el propio código. Úsalo para aprender y revísalo antes de fiarte de él.

## Qué muestra

| Columna | Dato | Origen |
|---|---|---|
| CPU | % de tiempo de procesador ocupado | `GetSystemTimes` |
| RAM | % de memoria física en uso | `GlobalMemoryStatusEx` |
| GPU | % de uso de la gráfica NVIDIA | NVML |
| VRAM | GB de memoria gráfica en uso | NVML |
| TEMP | temperatura de la GPU | NVML |
| GPU W | vatios que consume la GPU | NVML |
| BAT W | vatios que consume todo el equipo (solo funcionando con batería) | `CallNtPowerInformation` |

Cada valor lleva una barrita de nivel que pasa a ámbar y a rojo cuando es alto. Sin gráfica NVIDIA, las cuatro columnas de GPU no aparecen.

Los indicadores van dentro de un panel azulado con borde, más claro que la barra de tareas, que delimita el grupo. El tono lo distingue del panel blanco de MonitorIA, un widget hermano que mide el consumo de las herramientas de IA.

- **Pasar el ratón por un indicador:** se resalta y muestra su propio detalle (memoria en uso, libre y total; resumen de la gráfica; etc.).
- **Clic:** abre el Administrador de tareas.
- **Clic derecho:** casillas para elegir qué indicadores se ven (la elección se conserva), «Iniciar con Windows» y «Cerrar el widget».

## Requisitos

- Windows 11 de 64 bits.
- .NET Framework 4.8, que ya viene con Windows 11. No hace falta Visual Studio ni el SDK de .NET.
- Opcional: gráfica NVIDIA con su driver, para las columnas de GPU.

## Instalación

1. Descarga o clona el repositorio.
2. Haz doble clic en `Instalar.cmd`.

El instalador hace cuatro cosas, todas en tu usuario y sin permisos de administrador:

1. Compila `MonitorBarra.exe` desde el código, aunque ya hubiera uno en la carpeta.
2. Lo copia a `%LOCALAPPDATA%\Programs\MonitorBarra`.
3. Añade la entrada `MonitorBarra` en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` para que arranque con Windows.
4. Lo pone en marcha.

`Desinstalar.cmd` deshace los tres últimos pasos.

Para compilar sin instalar:

```powershell
powershell -ExecutionPolicy Bypass -File .\compilar.ps1
```

## Diagnóstico

| Opción | Qué hace |
|---|---|
| `MonitorBarra.exe --dump salida.txt` | Escribe una lectura de todos los sensores y de la posición de la barra, y termina. |
| `MonitorBarra.exe --bench salida.txt` | Mide el coste en CPU de cada grupo de lecturas (20 repeticiones). |
| `MonitorBarra.exe --sin-pausa` | Funciona normal, pero sin pausarse con la sesión bloqueada. |
| `MonitorBarra.exe --avisos salida.png` | Dibuja en una imagen el contenido de todos los avisos emergentes, con datos reales. |

## Estado de las pruebas

Todo se comprobó en un solo equipo: portátil con Windows 11 Pro (build 26300), Ryzen 7 4800H, GTX 1660 Ti, pantalla de 1920×1080 al 125 %, barra centrada, tema claro y siempre enchufado.

| Comprobado | Cómo |
|---|---|
| Compila con el `csc.exe` de Windows | Ejecutando `compilar.ps1` |
| Se coloca a la izquierda de Inicio, por encima de la barra | Captura de pantalla y orden Z de las ventanas |
| Con la barra alineada a la izquierda se coloca junto a la bandeja | Captura de pantalla |
| El panel es más claro que la barra y distinto del de MonitorIA | Color medido en una captura: luminancia 240 frente a 230–235 de la barra (tema claro) |
| Uso, temperatura y vatios de la GPU | Comparados con `nvidia-smi` |
| Memoria RAM | Comparada con la que informa el sistema (9,3 frente a 9,7 GB, leídas con segundos de diferencia) |
| Se pausa con la sesión bloqueada | 16 ms de CPU en 10 s durante el bloqueo |
| Menú del clic derecho: se abre, las casillas muestran y ocultan indicadores al instante, la elección se guarda y sobrevive a un reinicio, y se cierra con Escape o con un clic fuera | Ratón real (control de escritorio) y capturas de pantalla |
| Sigue por delante de la barra después de tomar el foco | Orden de las ventanas y captura, tras corregir un fallo que lo dejaba tapado |
| Vuelve solo si otro programa lo minimiza | Minimizado a la fuerza dos veces: restaurado en 1 s o menos; la versión anterior seguía minimizada a los 4 s |
| Se oculta cuando algo ocupa la pantalla completa | Visto una vez, con la capa de control de pantalla del asistente |
| El instalador copia, registra el arranque y lanza | Leyendo el registro y la ruta del proceso |
| Alineado con MonitorIA: mismas filas para etiquetas, valores y barritas, mismo ancho de columna y de barrita, mismos huecos | Medido fila a fila en una captura con los dos widgets juntos |
| Contenido de los avisos emergentes de cada indicador | Imagen generada con `--avisos` |
| Consumo propio | ≈0,15 % de CPU total (328 ms en 15 s, 16 hilos) y entre 78 y 100 MB de RAM |

**Sin probar:**

- El clic izquierdo (abrir el Administrador de tareas), que los avisos emergentes y el resaltado aparezcan al pasar el ratón, y las opciones «Iniciar con Windows» y «Cerrar el widget» del menú.
- Que se oculte con un vídeo o un juego a pantalla completa.
- Que se recupere si se reinicia el Explorador de Windows.
- Que arranque de verdad tras reiniciar el equipo, y `Desinstalar.cmd`.
- La columna BAT W (el equipo estuvo siempre enchufado) y el % de CPU frente al Administrador de tareas.
- Tema oscuro (incluidos los colores del panel), barra con ocultación automática y recorte de columnas por falta de sitio.
- Equipos sin NVIDIA o sin batería, varios monitores, otras escalas de pantalla, Windows 10.

## Limitaciones conocidas

- **Depende de detalles internos de Windows.** Localiza el botón Inicio por un identificador no documentado de la barra de tareas; una actualización de Windows puede romperlo.
- **CPU.** El porcentaje se calcula por tiempo de uso y puede salir algo más bajo que en el Administrador de tareas.
- **VRAM.** Marca unos 0,17 GB más que `nvidia-smi` (probablemente memoria reservada por el driver; sin confirmar).
- **GPU.** Solo se mide la gráfica NVIDIA; las integradas de AMD o Intel no.
- **Vatios totales.** Windows solo los da funcionando con batería.
- **Un monitor.** Solo se muestra en la barra de la pantalla principal.

## Seguridad

Qué hace y qué no hace el programa:

- **No usa la red.** No hay ninguna llamada a Internet: ni telemetría, ni actualizaciones, ni descargas.
- **No pide permisos de administrador.** Todo se ejecuta con los permisos de tu usuario.
- **Solo lee.** Consulta sensores del sistema y la posición de la barra de tareas. Lo único que escribe es, en el registro de tu usuario, la entrada de arranque (opción «Iniciar con Windows» o el instalador) y los indicadores ocultos; y, en los modos de diagnóstico, el archivo de salida que tú indiques.
- **No se distribuye ningún ejecutable.** Se compila en tu equipo desde un único archivo de código que puedes leer antes.

Medidas tomadas tras una revisión posterior a la publicación:

- Las DLL del sistema y de NVIDIA se cargan solo desde `System32`, no desde la carpeta del programa.
- El Administrador de tareas y las herramientas que usa el instalador se llaman por su ruta completa.
- El instalador compila siempre desde el código: si ya hay un `MonitorBarra.exe` en la carpeta, lo borra en vez de instalarlo.

Lo que conviene saber:

- `Instalar.cmd` ejecuta `compilar.ps1` con `-ExecutionPolicy Bypass`. Afecta solo a esa ejecución y a ese archivo; no cambia la configuración de PowerShell.
- El programa se instala en una carpeta de tu usuario. Cualquier otro programa que se ejecute con tu usuario podría sustituirlo, igual que podría añadir su propia entrada de arranque: no protege frente a un equipo ya comprometido.
- Esta revisión la hizo el mismo asistente de IA que escribió el código. No es una auditoría independiente.

## Material formativo

- [docs/COMO-FUNCIONA.md](docs/COMO-FUNCIONA.md): las ideas técnicas del widget y cómo añadir una columna.
- [docs/COMO-SE-HIZO-CON-IA.md](docs/COMO-SE-HIZO-CON-IA.md): el proceso completo con el asistente, con las mediciones, los errores que cometió y lo que enseñan.
- En [`MonitorBarra.cs`](MonitorBarra.cs), las etiquetas `[LECCIÓN]` marcan decisiones que salieron de medir o de corregir un error, e `[IA-REVISAR]` marca los puntos donde el código generado merece desconfianza.

## Licencia

[MIT](LICENSE).
