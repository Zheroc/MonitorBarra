# Cómo se hizo con IA

Este documento cuenta cómo se construyó MonitorBarra con un asistente de IA (Claude, en la aplicación de escritorio Claude Code), incluidos los errores del asistente. La primera versión salió de una sola sesión; los cambios posteriores (apartados 9 y 10) llegaron días después. Sirve como caso de estudio: qué se le puede delegar a una IA, cómo se comprueba lo que entrega y dónde sigue haciendo falta el criterio de una persona.

Quien dirigió la sesión no escribió ni una línea de código: pidió, aprobó y decidió.

## La petición

Todo empezó con una frase:

> Quiero crear un widget para la barra de tareas de windows que permita ver los valores clave de consumo del PC (y colocarlo en la parte izquierda del símbolo de windows.

Después solo hubo tres intervenciones más: aprobar la instalación, preguntar si convenía publicarlo y pedir que se preparase el repositorio con fines formativos.

## Lo que el asistente decidió sin preguntar

La frase deja mucho abierto. El asistente lo resolvió por su cuenta, y cada punto es una decisión que la persona podría haber querido tomar:

| Ambigüedad | Decisión del asistente |
|---|---|
| «Consumo» puede ser uso de recursos o vatios | Mostrar las dos cosas: porcentajes de uso y vatios donde Windows los da. |
| Qué tecnología usar | C# con WPF, compilado con el compilador que ya trae Windows, para no instalar nada. |
| Cómo «poner algo» en la barra, si Windows no lo permite | Una ventana transparente superpuesta, con la barra como dueña. |
| Qué pasa al hacer clic | Abrir el Administrador de tareas. |
| Cada cuánto se actualiza | Una vez por segundo. |

**Para quien aprende:** una petición corta delega también todas las decisiones que no menciona. Si alguna te importa, dila; si no, pide al asistente que te enumere lo que ha supuesto.

## El proceso, paso a paso

### 1. Mirar antes de escribir

Antes de programar, el asistente inspeccionó el equipo: qué compilador había, qué gráficas, si había batería, y cómo era la barra por dentro. De ahí salieron datos concretos que condicionaron el diseño: no había SDK de .NET pero sí `csc.exe`; había una NVIDIA con `nvidia-smi`; y la barra exponía un elemento llamado `StartButton` en x=490, con un hueco libre de unos 420 px a su izquierda.

### 2. Primera versión: funcionaba y estaba mal

La primera versión compiló a la primera y la captura de pantalla era correcta: el widget estaba en su sitio y los números eran verosímiles. Con un «¿funciona?» visual, el trabajo habría terminado ahí.

Al medir el consumo del propio widget apareció el problema: **13,5 s de CPU en sus primeros segundos y 1,67 s de CPU cada 10 s en reposo**. Un monitor de consumo que gasta un 17 % de un núcleo.

### 3. Una hipótesis equivocada

El asistente culpó a la librería administrada de UI Automation (`System.Windows.Automation`), que tiene fama de pesada, y la sustituyó por declaraciones COM escritas a mano. No midió antes de cambiar.

El resultado: el arranque seguía costando más de 7 s de CPU. La hipótesis era, como mucho, una parte pequeña de la explicación, y el cambio dejó en el código su parte más frágil.

### 4. Medir cada pieza por separado

Entonces sí se cronometró cada llamada de forma aislada:

| Operación | Reloj | CPU |
|---|---|---|
| Inicializar los contadores de rendimiento (PDH) | 9,6 s | 16,7 s |
| Inicializar la librería de NVIDIA | 0,18 s | 0,22 s |
| 20 lecturas de vatios de la GPU | 0,04 s | 0,06 s |

El arranque lento era el contador de CPU, elegido precisamente por ser «el dato exacto del Administrador de tareas». Se sustituyó por una lectura directa de tiempos de CPU: menos fiel, pero instantánea.

### 5. Todavía quedaba otro

Tras ese cambio, el consumo en reposo seguía en 1,42 s de CPU cada 10 s. Se añadió al programa un modo de diagnóstico (`--bench`) que mide cada grupo de lecturas:

| Grupo (20 repeticiones) | CPU |
|---|---|
| Sensores | 0,13 s |
| Localizar la barra y el botón Inicio | 1,28 s |

Buscar el botón Inicio costaba entre 185 y 541 ms cada vez; releer la posición de un botón ya encontrado, unos 3 ms. La solución fue buscarlo una vez y guardarlo.

### 6. Un accidente útil

Una captura de comprobación salió con un fondo de pantalla en lugar de la barra. El equipo se había bloqueado durante las pruebas. De ese accidente salió una mejora que nadie había pedido: el widget deja de leer cuando la sesión está bloqueada.

### 7. Resultado

| Versión | CPU en reposo | Memoria |
|---|---|---|
| Primera | 1,67 s cada 10 s | 107 MB |
| Sin PDH y con la API COM | 1,42 s cada 10 s | 80 MB |
| Final (botón Inicio en caché) | 0,22–0,26 s cada 10 s | 78–100 MB |

Instalado, el widget gasta alrededor del 0,15 % de la CPU total del equipo.

### 8. Instalar y publicar: decide la persona

El asistente dejó el widget funcionando, pero **no lo instaló por su cuenta**: registrar un programa en el arranque de Windows es un cambio permanente, así que preguntó y esperó a la aprobación. Lo mismo con este repositorio: lo preparó en local y dejó la publicación como un paso aparte.

### 9. La revisión de seguridad llegó después de publicar

Con el repositorio ya público, quien dirigía la sesión pidió confirmar que no contenía información sensible ni vías de ataque. La revisión no encontró datos personales ni secretos, pero sí tres descuidos del código original:

| Descuido | Riesgo | Arreglo |
|---|---|---|
| `nvml.dll` y `powrprof.dll` se pedían solo por su nombre | Windows busca primero en la carpeta del programa, que es escribible por el usuario: una DLL falsa dejada ahí se cargaría en cada inicio de sesión | Buscar las DLL únicamente en `System32` |
| `taskmgr.exe` se lanzaba por su nombre | Podría ejecutarse otro archivo con ese nombre | Ruta completa |
| El instalador llamaba a `powershell`, `reg`, `taskkill` y `timeout` por su nombre | `cmd` ejecuta antes un archivo con ese nombre que esté en la carpeta actual | Rutas completas |

Ninguno permitía atacar el equipo desde fuera: todos exigen que alguien pueda ya escribir archivos en él. Aun así, son los descuidos clásicos que facilitan que un programa malicioso se quede instalado, y el asistente los escribió sin avisar de ellos.

El primero se comprobó con una prueba: se dejó un archivo falso llamado `nvml.dll` junto al ejecutable. La versión publicada intentó cargarlo y se quedó sin datos de GPU; la corregida lo ignoró y leyó la GPU con normalidad.

### 10. Dos sesiones de IA en la misma carpeta

La elección de indicadores desde el menú se pidió en la sesión que había creado el widget. Al ir a editar el código, la sesión se encontró con que el archivo ya no era el que conocía: otra sesión de IA, abierta para un widget hermano, había escrito esa misma función en la misma carpeta y la tenía a medias, sin confirmar.

Lo que pasó, en orden:

1. La primera sesión creó una rama nueva antes de editar, como hacía siempre. Como las dos comparten carpeta, eso cambió de rama también a la otra sin que lo supiera.
2. Su edición automática se detuvo sola: buscaba un texto exacto que ya no estaba. No llegó a escribir nada.
3. Al investigar encontró un commit que no era suyo, hecho segundos antes. Deshizo el cambio de rama, no tocó los archivos y preguntó a la persona quién debía terminar.
4. Mientras tanto, la otra sesión confirmó su trabajo, lo instaló y lo publicó.

No se perdió nada, en parte por suerte: si la edición hubiera sustituido el archivo entero en lugar de buscar fragmentos, habría borrado el trabajo de la otra sesión sin dejar rastro.

### 11. La primera prueba real del menú

El menú del clic derecho llevaba una semana publicado, y con casillas nuevas, sin que nadie hubiera hecho clic derecho. Probarlo costó cuatro intentos, y cada tropiezo enseñó algo:

1. **Clic simulado con mensajes de ventana.** No abrió nada. La primera vez no significaba nada (la pantalla estaba bloqueada); la segunda, tampoco: el programa ignora esos mensajes si el cursor real no está encima. Una prueba que falla no siempre dice algo sobre lo probado.
2. **Control real del ratón.** La herramienta que lo permite cubre la pantalla con una capa propia, y el widget, que se oculta cuando algo ocupa toda la pantalla, se ocultó. De rebote quedó comprobada esa función, que tampoco se había probado nunca. Para seguir hubo que arrancar el widget en su modo de pruebas.
3. **El menú se abrió, y el widget desapareció.** El orden de las ventanas mostraba la barra de tareas por delante del widget y de su menú. La regla en la que se apoyaba todo el diseño («una ventana con dueño queda siempre por encima de su dueño») tiene una excepción cuando la ventana toma el foco, y solo se había comprobado en reposo. Se corrigió con `StayAboveTaskbar`.
4. **El instrumento también engañaba.** Las capturas de la herramienta de control seguían mostrando el widget oculto y el menú cortado después del arreglo. No eran fieles: la herramienta recompone la imagen ventana a ventana. Una captura directa de la pantalla mostró que todo estaba bien. Antes de descubrirlo, el asistente ya había cambiado la posición del menú para corregir un corte que en realidad venía del fallo anterior. Un intento posterior de afinar esa posición no pudo probarse con el ratón, y se retiró para dejar la variante comprobada.

Con el ratón real quedó comprobado que el menú se abre, que las casillas muestran y ocultan indicadores al instante, que la elección se guarda y sobrevive a un reinicio, y que el menú se cierra con Escape o con un clic fuera.

La prueba tuvo además un efecto secundario: la herramienta de control minimizó las demás ventanas, entre ellas la del widget hermano, que al no tener botón en la barra quedó como una pestaña en una esquina. Hubo que restaurarla a mano. Más tarde le ocurrió lo mismo a MonitorBarra, y desde entonces los dos widgets se restauran solos.

### 12. «Parece alineado» no es una medida

Con los dos widgets ya juntos en la barra, se pidió comprobar que estaban alineados. A simple vista lo estaban: misma altura de panel, mismos márgenes, mismas fuentes. El asistente no se quedó en la captura: recorrió la imagen fila a fila y encontró que el texto y las barritas de MonitorBarra estaban un píxel por debajo de los de MonitorIA.

La causa no estaba en ninguna medida, que eran las mismas, sino en la estructura: un widget centraba el contenido directamente y el otro dentro de un borde con margen, y el redondeo a píxeles los separaba. Se corrigió copiando la estructura, no ajustando un número a ojo, y se volvió a medir: las tres franjas de contenido coinciden fila por fila.

De paso se igualaron el ancho de columna y el de la barrita, y cada indicador pasó a tener su propio aviso emergente, como en el widget hermano. Para revisar esos avisos sin mover el ratón se añadió un modo de diagnóstico (`--avisos`) que los dibuja en una imagen.

## Qué enseña este caso

1. **«Funciona» no es «está terminado».** La primera versión superaba cualquier comprobación visual. El defecto solo apareció al medir algo que nadie había pedido medir. Pide siempre al asistente que mida lo que importa del resultado (aquí, su propio consumo).

2. **Las hipótesis de una IA suenan igual de seguras cuando son falsas.** La explicación «la librería administrada es pesada» era razonable y estaba mal. Lo que la desmintió no fue otra explicación mejor, sino un cronómetro. Ante un diagnóstico, pregunta: «¿lo has medido o lo supones?».

3. **Comprobar contra una fuente independiente.** Las lecturas de la GPU se compararon con `nvidia-smi`. Esa comparación encontró una discrepancia real en la VRAM (unos 0,17 GB) que sigue sin explicación confirmada y está documentada como tal.

4. **El código escrito de memoria es el más peligroso.** Las declaraciones COM y la estructura de la batería no salieron de ninguna documentación consultada, sino de lo que el modelo recordaba. Compilan y dan resultados correctos en un equipo; eso no demuestra que estén bien. En el código llevan la etiqueta `[IA-REVISAR]`.

5. **Lo que no se probó hay que decirlo.** El menú, el aviso emergente, la pantalla completa y el reinicio del Explorador están razonados pero no probados. La lista completa está en el [README](../README.md#estado-de-las-pruebas). Un asistente tiende a entregar; exigirle la lista de lo no comprobado es parte del trabajo de quien lo dirige.

6. **Un solo equipo no es una prueba.** Todo lo medido aquí vale para un portátil concreto. El coste de 10 s de los contadores de rendimiento, por ejemplo, puede no reproducirse en el tuyo.

7. **Los cambios permanentes los aprueba una persona.** Instalar, arrancar con Windows y publicar son decisiones, no tareas.

8. **La seguridad hay que pedirla, y antes de publicar.** El asistente entregó código que funcionaba y lo documentó con cuidado, pero no revisó su seguridad hasta que se lo pidieron, con el repositorio ya público. Una pregunta directa («¿qué vías de ataque tiene esto?») encontró en minutos tres descuidos que llevaban ahí desde la primera versión.

9. **Una carpeta, una sesión.** Dos asistentes trabajando sobre los mismos archivos no se ven entre sí: cada uno cree que el código es como lo dejó. Si necesitas dos a la vez, dales carpetas separadas (o ramas en copias de trabajo distintas) y une el resultado después. Y cuando un asistente encuentre cambios que no reconoce, lo correcto es lo que aquí se hizo tarde: parar y preguntar, no «arreglarlo».

10. **Desconfía también del instrumento.** Dos de los cuatro intentos de prueba fallaron por la herramienta, no por el programa, y una captura infiel estuvo a punto de justificar un cambio innecesario. Cuando una comprobación contradice lo esperado, verifica primero con qué estás mirando; y un cambio que no has podido probar no debe quedarse solo porque «parece mejor».

## Dónde mirar en el código

Las etiquetas de [`MonitorBarra.cs`](../MonitorBarra.cs) enlazan esta historia con el código:

| Etiqueta | Qué marca | Dónde aparece |
|---|---|---|
| `[LECCIÓN]` | Una decisión que salió de medir o de corregir un error | Atributo de carga de DLL (antes del espacio de nombres), interop COM, `Sensors.ReadCpu`, `BarLocator`, `Overlay.Place`, `App.OnStartup`, `App.Loop`, `Program.Bench` |
| `[IA-REVISAR]` | Código que merece desconfianza: no documentado, escrito de memoria o sin probar | `SYSTEM_BATTERY_STATE`, NVML, interop COM, `BarLocator.Query`, `Overlay` (ventana con dueño y menú), `App.Apply` |

## Ejercicios

Para practicar con un asistente de IA sobre este mismo código, de menor a mayor dificultad:

1. **Cerrar la lista de pendientes.** Prueba a mano cada punto de «Sin probar» del README y anota el resultado. Es la forma más directa de ver cuánto de lo «razonado» era cierto.
2. **Verificar el interop.** Contrasta las declaraciones COM con `UIAutomationClient.h` del SDK de Windows. ¿Acertó el asistente con el orden de los métodos?
3. **Explicar la VRAM.** Averigua por qué el widget marca más memoria gráfica que `nvidia-smi` y corrígelo o documenta la causa.
4. **Añadir una columna.** Sigue los pasos de [COMO-FUNCIONA.md](COMO-FUNCIONA.md) para mostrar la velocidad de red. Mide su coste con `--bench` antes y después.
5. **Soportar otras gráficas.** Añade el uso de GPU para gráficas AMD o Intel. La vía evidente son los contadores de rendimiento, los mismos que aquí costaron 10 s de arranque: ¿hay otra?
6. **Quitar el sondeo.** El widget pregunta la posición de Inicio cada segundo. UI Automation permite suscribirse a cambios. ¿Compensa la complejidad?

En todos, aplica la misma regla que esta sesión aprendió por las malas: pide al asistente que mida antes de dar por bueno un cambio.
