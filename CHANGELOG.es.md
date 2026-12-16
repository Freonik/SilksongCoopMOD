# Registro de cambios

[English](CHANGELOG.md)

## 0.70.0 (sin publicar todavía)

- **Arreglado: revivir se quedaba atascado.** Si un jugador moría de verdad mientras el anfitrión aún veía a alguien en
  pie, el anfitrión lo seguía teniendo como «caído» para siempre. Desde entonces, «X te está levantando» empezaba y se
  cortaba una y otra vez y nunca terminaba.
- **Arreglado: flotar en el aire al volver del menú estando caído.** Hornet podía volver sin gravedad y volar por la
  sala. Ahora recupera su física normal si algo la dejó así.
- **Arreglado: un personaje nuevo empezaba con los fragmentos de máscara y de carrete del anfitrión ya recogidos.** Nunca
  podía conseguirlos. Ahora un personaje nuevo empieza sin nada recogido.
- **Arreglado: un bind que no levanta a nadie ya no gasta seda.** Si tu compañero se levantó antes de que terminara tu
  bind, o el anfitrión dijo que no, recuperas la seda.
- **Arreglado: un final con parry (el Fantasma) ya no espera a los caídos ni a quien tiene la pausa**, y Hornet siempre
  recupera el mando si el parry falla. El jefe ya no cambia de manos a mitad del final, y el final ya no se pierde si
  empieza mientras tu compañero aún carga la sala.
- **Arreglado: capturar un enemigo siendo el anfitrión** ahora levanta la sala para todos, como con los invitados.
- **Arreglado: la hierba y las plataformas tras reconectar.** Podían dejar de reaccionar a tu compañero después de salir y
  volver a entrar.
- **Arreglado: misiones.** Si dos jugadores terminaban partes distintas de la misma misión, el último en guardar pisaba
  lo del otro. Ahora cuentan las dos. Un personaje recuperado ya no recibe dos veces la recompensa de una misión, y tras
  reconectar una misión que el grupo vuelve a terminar (como un encargo) vuelve a dar su recompensa.
- **Arreglado: puertas con llave.** Si dos jugadores abrían la misma puerta a la vez, se gastaban dos llaves. Ahora cada
  uno paga una sola.
- **Arreglado: los péndulos con pinchos se balanceaban al revés** en la pantalla de tu compañero, más o menos la mitad
  de las veces.
- **Arreglado: «Ir con» desde el mar podía dejar la pantalla cargando para siempre** al acabar la pesca. Del mar se
  vuelve en el bote, como en el juego.
- **Arreglado: la pausa no se podía cerrar** si algo seguía en marcha detrás, como el bote que te trae de vuelta de la
  pesca.
- **Al expulsarte vuelve a salir «El host te sacó de la partida».** Lo tapaba un aviso sobre tu personaje.
- **Arreglado: los regalos de rosarios** podían crear rosarios si los gastabas mientras el regalo iba de camino.
- **Arreglado: el guardado.** El mundo ya no se guarda mientras aún está cargando, y el personaje del invitado se confirma
  solo cuando ya está en el disco. Al cambiar de anfitrión se guarda en orden.
- **Arreglado: la pesca en el mar** ahora muestra los peces vivos a quien llega tarde. Si se va quien la empezó, la
  ronda acaba para los demás y la siguiente vuelve a funcionar (antes ya no salían peces).
- **Arreglado: sonidos y apariciones de algunas salas de jefe** podían salir dos veces en la pantalla de tu compañero.
- **Arreglado: golpear un objeto que se rompe o un montón de botín a veces no hacía nada.**
- **Arreglado: la primera escena del bind quedaba como vista para todos** cuando la veía un invitado.
- **Arreglado: un tirón de 60 ms** al aparecer el doble de tu compañero (como en los dados o en el final del Fantasma).
- **Actualizador e instaladores:**
  - **El actualizador del juego ya no cambia BepInEx** si no lo puso nuestro instalador.
  - **macOS y Linux: actualizar ya no estropea `run_bepinex.sh`.** El juego podía dejar de arrancar con el script.
  - **Si el mod está apagado porque la versión del juego aún no está comprobada, igual avisa de una versión nueva del
    mod.**
  - Se reconocen las versiones con sufijo (como `v0.70.0-hotfix`).
  - **Al instalar se quitan los archivos del mod que la versión nueva ya no trae**, y los restos del actualizador.
  - **macOS y Linux: al desinstalar se conservan tus ajustes y skins**, y BepInEx solo se quita si lo puso nuestro
    instalador.
- **Conexión:**
  - **Un mensaje equivocado o tardío durante el saludo ya no corta la conexión** con «código incorrecto».
  - **Un saludo tardío ya no cierra una conexión que ya funcionaba.**
  - Los mensajes grandes no fiables ya no pierden memoria.
  - Al salir de una partida, la despedida se manda en unas pocas tandas cortas y no toda a la vez.
- **Menús:**
  - **Ya no se crea un mundo dos veces con doble clic**, y se muestran los errores al crear o borrar. «Sí, borrar» ya no
    sale elegido de entrada.
  - **Mando:** el menú ya no pierde la selección cuando se oculta el botón elegido. Llegar a un campo de texto ya no
    empieza a escribir (se pulsa A), y B deja de escribir sin salir del menú. Antes, con el mando no se podía salir de un
    campo de texto.
  - **Expulsar vuelve a preguntar si cambia la lista de jugadores**, para no expulsar nunca a otro.
  - **Las skins que nunca llegaron se vuelven a pedir.**
- **Estabilidad:**
  - Un arranque fallido ya no deja medio mod funcionando, y el juego siempre se puede cerrar.
  - **El registro ya no se llena con el mismo error:** guarda las primeras copias y luego un resumen, hasta 10 MB.
  - Si falta el archivo principal de guardado, se usa la copia completa más nueva.
  - Menos trabajo en cada fotograma con los péndulos, el ascensor de las minas, los aros del raíl y el marcador de las
    pulgas.
- Protocolo de red 39: todos necesitan la 0.70.0.
- **macOS y Linux:** si instalaste con un `install.sh` anterior, el actualizador del juego ya no actualiza BepInEx.
  Ejecuta una vez el `install.sh` nuevo para arreglarlo.

## 0.69.0 (15/12/2026)

- **Cuarto Coro (el jefe de la lava), igual en las dos pantallas:**
  - **La cabeza ya no sale lejos del cuerpo.** El cuerpo se mueve suave y se da la vuelta a la vez que la cabeza en
    todas las pantallas. Eso también era lo que parecía lag del jefe.
  - **El destello de las manos, el puñetazo y las corrientes de aire** salen en el mismo sitio para todos.
  - **La fase no vuelve atrás** cuando el jefe pasa a moverlo otro PC. Antes seguía atacando como en una fase anterior y
    el suelo se rompía distinto para cada uno.
  - **La entrada:** la lava estalla y el jefe sale de ella a la vez en todas las pantallas. Antes el compañero lo veía
    aparecer de golpe, ya rugiendo.
  - **La muerte:** ya no muere dos veces en la pantalla del compañero. Las rocas que explotan al final le volvían a
    quitar vida y la muerte empezaba de nuevo.
  - **Los trozos de las rocas** que explotan caen en el mismo sitio para todos.
  - **Los brazos y las manos van con el cuerpo.** Antes, en la pantalla del compañero, las manos cruzaban la sala de golpe
    antes del barrido.
- **Los enemigos y los jefes ya no dan tirones en la pantalla del compañero.** Antes saltaban hacia delante y volvían
  cuando el golpe congelaba el juego un instante, al frenar en seco, al moverse tras estar quietos y al pasar a moverlos
  otro PC.
- Arreglado un error al revisar los objetos de una sala.
- Protocolo de red 38: todos necesitan la 0.69.0.

## 0.68.0 (14/12/2026)

- **Arreglado: llamar a la Bestia Campana.** Cuando alguien la llamaba en una estación, solo llegaba en su pantalla: el
  compañero seguía viendo «Llamar» con la estación vacía. Ahora llega para todos los de la sala, y cualquiera puede
  usarla para viajar.

## 0.67.0 (14/12/2026)

- **Sin cortes por microcortes de hasta un minuto:** la conexión aguanta 60 s sin datos antes de cortarse (antes 30).
- **Arena de la colonia de hormigas:** el enemigo que se va del campamento al empezar la pelea ya no se queda tirado en la
  pantalla del compañero, y la arena termina igual para todos.
- **Enemigos que nadie podía matar:** si salías de una sala con el compañero caído dentro y volvías, cada PC creía que los
  enemigos los movía el otro: se quedaban quietos y no morían. Ahora el que se queda en la sala los toma aunque esté caído,
  y al volver te los pasa.
- **Bayas de musgo para los dos:** la que suelta el bicho volador que la lleva (al morir o al oír la aguja) y la que cae
  de una enredadera al golpearla salen también en la pantalla del compañero, aunque lo haga el otro jugador. Cada uno coge
  la suya.
- **Estaciones de la Bestia Campana:** si la abre (paga) un compañero, en tu pantalla ya no queda «Inspeccionar» encima
  del poste: sale «Viajar» y la bestia llega como en la suya.
- **Santuarios de habilidad:** al entrar un compañero en la sala ya no aparece alrededor del santuario la nube de seda
  que parece el grito de un jefe (en el de la lanza de seda tapaba media pantalla). Las partículas de la sala solo se
  reinician si ya estaban en marcha.
- **Peleas de jefe que no empezaban:** dentro de la arena (entre sus rejas) cuentas como presente aunque no estés en el
  centro. Antes, si uno cruzaba hasta el fondo de la arena de la Bestia Campana y el otro entraba después, cada uno
  esperaba al otro y la pelea no empezaba nunca.
- **Abrir un mundo con el PC atascado:** un tirón largo del PC al cargar ya no hace que el mundo «no llegue a cargarse» y
  te devuelva al título.
- **Revivir gratis:** «Seda para revivir» tiene una opción más, «Gratis».
- Arreglado un error en las lámparas rotas de la colonia de hormigas al golpearlas un compañero.

## 0.66.0 (no salió sola, va incluida en la 0.67.0)

- **Funciona con el parche de Silksong del 14 de diciembre (1.1.33404).** El mod sigue funcionando también con la
  1.1.33339; todos en la partida tienen que tener la misma versión del juego. El parche no cambia nada del guardado: tus
  partidas siguen igual.
- **Aros que suben al colgarse:** lo que el parche les engancha al arrancar y al parar (sonidos y efectos de la sala)
  también se ve y se oye cuando el aro lo mueve un compañero.
- **Enemigos que mueve otro PC:** si en ese PC una parte del enemigo no hace daño porque está apagada (el parche añade
  una forma de apagarla y encenderla con retraso), en tu pantalla tampoco te lo hace.
- **Menos archivos en cada versión publicada:** el botón **Actualizar** usa cuatro archivos para los tres sistemas en vez de
  quince, y sigue bajando solo lo que cambió. Ahora también actualiza desde el juego con la 1.1.33339 (antes pedía el
  instalador si tu juego no era la última versión). Desde una 0.61.0 hay que instalar esta con el instalador, una vez.
- **El aviso de versión nueva ya no tapa «Volver»:** en el título y en los menús del mod los avisos de abajo a la derecha
  se corren a la derecha de los botones, y el de la versión nueva se quita al abrir **Multijugador**.
- Protocolo de red 36: todos necesitan la 0.66.0.

## 0.65.0 (no salió sola, va incluida en la 0.67.0)

- **Sin tirones del mod durante el juego.** Ningún fotograma del mod debería pasar de unos 5 ms mientras juegas. Lo que
  antes se comía un fotograma entero ahora se reparte en varios, va en otro hilo o se hace con la pantalla a negro, cuando
  no se nota.
  - **Índice de la sala.** Los objetos de la sala se recorren una sola vez, a trozos de 1,5 ms por fotograma, y todas
    las partes del mod lo consultan. Antes, cada una buscaba por su cuenta entre todos los objetos cargados, con 7-10 ms
    por búsqueda.
  - **Enemigos al entrar en una sala.** El registro, las arenas, las FSM, los seguidores y los directores van ahora por
    pasos, en varios fotogramas. Antes eran 21-34 ms de golpe.
  - **Escenas juntos, barra de jefe y partículas de ambiente.** También se reparten en varios fotogramas. Las
    partículas vuelven a empezar con la misma semilla y los mismos pasos fijos en todos los PC.
    El nombre del jefe se busca sin despertar las FSM que aún no han empezado (antes, ~20 ms al aparecer la barra).
  - **Ascensores y plataformas de manivela.** Cuando un compañero cambia de sala, esperan al índice en vez de buscar
    por su cuenta (antes, ~13 ms en ese fotograma).
  - **Al empezar la partida.**
    - El código del mod se compila por adelantado en otro hilo.
    - Para saber qué crea Hornet, el código del juego se revisa en otro hilo. Los parches grandes se instalan con la
      pantalla a negro. Antes eran unos 80 fotogramas de 5-46 ms. Los pequeños, jugando, solo en un fotograma tranquilo
      del mod. Lo que se le cuelga a Hornet se revisa con la pantalla a negro en cada cambio de sala (antes, ~2–3 ms en
      el primer fotograma de cada sala).
    - Esa revisión empieza en el menú principal, con la Hornet del juego y con lo que lanza cada herramienta, así que los
      parches grandes entran en la primera carga. Antes, más de 100 esperaban a la siguiente sala (o a 5 minutos), y
      hasta entonces tu compañero no veía algunas de tus herramientas (la bomba de Pimpilo, los alfileres, el arpón).
    - La barra de jefe y el HUD de los compañeros se preparan durante la carga. Las letras de los nombres, mientras el
      juego monta el menú principal (antes, ~70 ms en el primer fotograma al hospedar o unirse).
  - **Compañeros a la vista.**
    - Sus sonidos y los de los enemigos ya no se traban buscando un clip que falta: lo cargado se recorre a trozos
      desde que carga la sala, y el sonido espera su turno sin perderse (antes, ~6 ms de golpe). Lo que espera a esa
      búsqueda tiene más margen antes de darse por tardío, y el registro dice cada 30 s cuántos sonidos del compañero
      no sonaron y por qué (tarde, sin clip, cola llena).
    - Al entrar el compañero en tu sala, las piezas de su Hornet se preparan en varios cuadros (antes, 5–7 ms de golpe).
      Cada pieza se poda una sola vez por partida, preparada de antemano (a trozos o con la pantalla a negro) aunque no
      haya nadie a la vista, y las siguientes salas la copian ya podada (antes se rehacía en cada sala, con piezas de
      hasta ~7 ms y hasta ~13 ms en el primer fotograma del compañero).
    - Lo que dibuja el compañero se busca entre lo cargado del juego solo con la pantalla a negro, en cada carga de sala.
      Antes, la primera vez que lo veías correr o golpear algo, esa búsqueda costaba 11–19 ms de golpe (solo la llamada
      del juego ya tarda 5–7 ms y no se puede repartir). Jugando, todo sale de lo que se preparó en la carga.
    - Lo que el juego crea en el momento dentro de otra pieza, como el impacto de los disparos de seda, ahora también se
      ve en la pantalla del compañero.
    - Los moldes de lo que lanza cada herramienta (balas, bombas, sierras) se preparan en el menú principal, así que la
      primera vez que aparece en tu pantalla ya no cuesta ~8 ms de golpe.
    - La oscuridad con un agujero de luz por jugador cuesta la mitad en cada cuadro (de ~1 a ~0,5 ms) y lee una copia
      reducida de la textura (de 11 MB a 0,7 MB de memoria).
  - **Cuando entra alguien.** El anfitrión ya no se traba: el personaje nuevo se prepara una vez, durante la carga.
    Antes le costaba 14 ms cada vez que entraba alguien. Quien se une lee el mundo recibido en otro hilo (antes, ~70 ms
    de golpe en el menú). El primer personaje que recibe ya no se vuelve a leer del disco para compararlo (de 7,5 a
    ~3 ms). Enviar el mundo a quien entra, o guardar su personaje, y guardar el mundo ya no van en el mismo fotograma
    (antes, 8–12 ms juntos). Enviarle el mundo se reparte en dos fotogramas: en uno se lee su personaje y en el siguiente
    se arma el mundo (antes, 5–7 ms en uno). El guardado automático espera unos segundos como mucho a un fotograma en que
    el mod no esté haciendo otra cosa.
  - **Mundo compartido.** Los datos del juego con estructura propia (misiones, monedas…) se comparan uno por fotograma
    (antes, los doce cada segundo en el mismo fotograma: ~2,3 ms, con picos de 6 ms).
  - **Ajustes del mod.** Se escriben en el disco en segundo plano, y lo pendiente se termina de escribir al cerrar el
    juego. Antes, apuntar la partida en «Recientes» al unirse costaba 16 ms de golpe, y también cada cambio de opción.
  - **Guardado del invitado.** Leer tu personaje cada 30 s es más rápido para los campos simples. La primera vez se
    compara con la lectura de siempre (con la pantalla a negro) y, si algo difiere, se sigue usando esa. El guardado
    automático se reparte en dos fotogramas (antes, ~5 ms en uno); el del banco y el de salir siguen enteros.
  - **El anfitrión al guardar a los invitados.** Cada 30 s por invitado, de 5–6 a ~3 ms: el personaje anterior ya no se
    lee del disco para compararlo (solo si el nuevo llega con menos progreso, para la copia de rescate).
  - **Guardar.** El texto de los guardados se escribe en el disco en segundo plano, y las copias del invitado que ya no
    hacen falta también se borran allí (antes, ~60 ms al volver un compañero).
- **Las lámparas con ruedas de la Fábrica se mueven igual para todos.** Antes, si un jugador golpeaba una, solo rodaba en
  su pantalla y en la de los demás se quedaba quieta. Ahora rueda en todas desde el mismo sitio y con la misma velocidad,
  queda parada en el mismo punto (si la física de un PC la deja un poco más allá, se desliza suave hasta allí) y, si cae
  por un borde, se rompe para todos. Funciona igual golpee quien golpee.
- **Tus partidas no cambian.** El formato del guardado es el mismo. Un mundo guardado con la 0.61.0 se abre igual con la
  0.65.0: se comprobó campo por campo, con los jugadores en el mismo sitio.
- Protocolo de red 35, como la 0.64.0: todos necesitan la misma versión.

## 0.64.0 (no salió sola, va incluida en la 0.67.0)

- **Skins de cualquier tamaño.** Ya no hay tope de 512 MB: todos reciben y guardan en el disco la skin entera. Para
  dibujarla, sus imágenes tienen que estar en la tarjeta gráfica (comprimidas a BC7, como las del juego), así que cada
  PC muestra lo que quepa en la suya, con el cuerpo primero (lo que no cabe se ve allí como la Hornet normal, y el
  registro lo dice una vez).
- **Las skins viven en el disco, no en la memoria.** Quien lleva una skin la manda directamente desde sus archivos, y el
  host reparte cada parte desde su caché: en memoria solo están las dos partes que van de camino, nunca la skin entera.
  Volver a entrar o volver a ponerse una skin la carga del disco sin mandarla otra vez.
- **Sin congelones de limpieza de memoria por las skins.** Las partes y las imágenes decodificadas reutilizan los mismos
  búferes, así que recibir o cargar una skin (800 MB en las pruebas) ya no hace que el juego se congele para limpiar
  memoria.
- **Sin saltito por cada imagen.** Cada imagen nueva de la skin costaba un fotograma de 15-30 ms: casi todo era buscar la
  hoja del juego entre todas las colecciones de sprites cargadas. Ahora se toma al dibujarse el sprite, y cada imagen se
  crea en un fotograma y se llena por trozos en los siguientes, sin ponerla antes a cero: 3 ms como mucho.
- **Sin tirón al ponerte tu skin.** Leer la carpeta de skins, buscar el HUD y preparar los sprites costaban fotogramas de
  10-14 ms cada uno; ahora la carpeta se lee en otro hilo, el HUD se busca solo bajo su cámara y lo demás se reparte en
  varios fotogramas (menos de 5 ms cada uno).
- Protocolo de red 35: todos necesitan la 0.64.0.

## 0.63.0 (no salió sola, va incluida en la 0.67.0)

- **La skin entera llega a los demás.** Una skin de hasta 512 MB se manda ahora completa, por partes: `Knight` (casi
  toda Hornet) llega primero y se ve enseguida, y el resto se añade según llega. Cada parte se guarda en cada PC, así
  que cambiar de skin o volver a entrar no la manda dos veces. Las de más de 120 MB ya no se recortan para los demás.
- **La red va tan rápido como dé tu conexión.** Los envíos grandes (skins, el mundo al entrar, una ráfaga al entrar en
  una sala) iban a 2 MB/s fijos; ahora cada conexión mide su propio retraso y acelera o frena sola, en los dos sentidos:
  hasta unos 7 MB/s con buena conexión, y más despacio en cuanto el retraso empieza a crecer, para que el juego nunca se
  trabe por un envío. Una skin de 270 MB tarda unos 40 s en red local (antes, 80 MB tardaban 42 s). Los mensajes del
  juego siempre van primero.
- **Acuses más rápidos.** Quien recibe confirma durante los envíos grandes sin esperar a su siguiente fotograma, y un
  paquete que llega desordenado ya no se descarta a alta velocidad: menos reenvíos y menos esperas de 200 ms.
- **Sin tirón al mandar una skin.** La skin se envía sin copiarla en el hilo principal (cada copia de 64 MB era un
  fotograma de 16 ms).
- **El host olvidaba su skin vieja.** Al cambiar de skin, el host se quedaba con la anterior en memoria.
- **Sin tirones al recibir una skin.** Cada parte de 64 MB daba dos congelones de 100-150 ms (la limpieza de memoria del
  juego) a quien la recibía: leer las imágenes dejaba unos 600 MB de basura por parte. Ahora se leen sin copias ni
  búferes temporales, y una skin de 270 MB llega con un congelón como mucho. Además las imágenes se codifican más rápido.
- **Tres jugadores o más.** El host pasa cada parte a los demás en cuanto le llega, con el cuerpo primero; si alguien
  entra después, le manda las partes de su caché en orden, también con el cuerpo primero.
- **El panel de compañeros ya no se queda sin máscaras** al quitarte una skin con hojas del HUD (o al cambiarla).
- **Un tope por jugador.** Nadie puede mandar más que una skin de verdad (512 MB): lo que pase de ahí se ignora y el host
  no lo reparte.
- Protocolo de red 34: todos necesitan la 0.63.0.

## 0.62.0 (no salió sola, va incluida en la 0.67.0)

- **Skins grandes.** Una skin de más de 120 MB ya no se queda sin cargar: tú la ves entera (hasta 384 MB) y a tus
  compañeros les llega lo que cabe, con `Knight` (casi toda Hornet) primero. Si una skin no se puede leer, el botón
  *Skin* lo dice y el motivo queda en `SilksongCoop.log`.
- **El HUD también lleva la skin.** Las hojas `HUD Cln` del pack cambian tus máscaras y tu seda. Solo lo ves tú: no se
  envía a los demás.
- **Packs copiados con sus carpetas.** Una skin con sus hojas dentro de `plugins\Patchwork\Spritesheets` (o de la
  carpeta del pack) ya sale en la lista.

## 0.61.0 (12/12/2026)

- **Las melodías de la Ciudadela, juntos.** En el puzle de los cilindros del Arquitecto, quien pisa la placa ya no
  empieza solo el coro: espera a que estén todos y empieza a la vez en todas las pantallas, y cada uno toca su Needolin
  y aprende la melodía. Lo mismo al abrir el ascensor con las tres melodías: las estatuas cantan para todos los de la
  sala y el ascensor se abre en todas las pantallas, sin tener que volver a entrar. La melodía del Director y la de la
  Bibliotecaria (el cilindro es de cada personaje) llegan a todos en cuanto alguien las aprende.
- **Actualizar desde el juego.** Con una versión nueva, *Multijugador › Actualizar* la instala sin salir del juego:
  baja de GitHub solo los archivos que cambiaron, también los de BepInEx si la versión nueva trae otro, comprueba la
  firma y cada archivo antes de tocar nada, y *Cerrar el juego* lo cierra para abrir ya la nueva. Si se corta a mitad,
  el juego vuelve a dejar lo que estaba al abrirse. Si la versión nueva es para otra versión de Silksong, pide el
  instalador. El menú principal avisa, con letra grande, cuando hay una versión nueva y cuando el mod se acaba de
  actualizar (con sus novedades). Lo que la actualización añade de BepInEx también lo quita «Desinstalar».
- **«Desatascar» también cierra charlas.** Si una charla, una pregunta de sí/no o el nombre de un personaje se quedan en
  pantalla, o Hornet se queda sin mando, «Desatascar» lo cierra todo como el juego (la pregunta, como un «No») y
  devuelve el mando sin moverla; si no había nada abierto, la lleva al último suelo seguro como antes. Con una charla
  pegada el juego no deja abrir la pausa: mantener la pausa 3 segundos hace lo mismo.
- **Una pregunta de sí/no ya no puede cobrar sola.** Cuando un compañero abre la misma cerradura o paga lo mismo mientras
  tú tienes la pregunta abierta, se cierra como un «No»; antes el juego usaba tu última respuesta y, si antes habías
  dicho «Sí» a otra cosa, podía cobrarte.
- **Caer al agua.** Quien caía nadando quedaba atrapado en la superficie del agua, con el juego devolviéndolo una y
  otra vez; ahora queda tendido en suelo seguro, como en la sal, y vuelve a nadar normal en cuanto lo levantan.
- **Menos tirones al entrar en una sala.** Medio segundo después de cargar una sala, varias funciones del coop la
  revisaban a la vez (enemigos, charlas, cerraduras, escenas, pasto, plataformas, escenario) y, con un compañero en la
  sala, eran tirones de 35 a 70 ms. Ahora se turnan, una por cuadro, y el peor cuadro queda por debajo de 20 ms. La
  barra de jefe ya no revisa la sala cuando no hay jefe (eran 40 ms en cada sala).
- **El final de revivir se oye con el volumen subido.** Con «Volumen de revivir» por encima del 100 %, el sonido de
  terminar de levantar a alguien se cortaba al instante y solo sonaba el del juego.
- **La muerte de un compañero ya no oscurece tu pantalla.** Con «Revivir a los caídos» apagado, cuando moría un
  compañero tú también veías el fundido a negro de su muerte, y sobre su cuerpo salía «Necesitas seda» como si
  pudieras levantarlo. Ahora ves caer su cuerpo y sigues jugando, y él vuelve a tu lado. El panel de compañeros
  tampoco dice ya «caída».

## 0.60.0 (no salió sola, va incluida en la 0.61.0)

- **La pesca del insecto del bote es una competencia.** Quien acepta jugar en el muelle de la bahía invita a los
  compañeros de la sala (pausa → Compañeros → «Viajar también»). Todos pescan en el mismo mar, con los mismos peces en
  todas las pantallas y el mismo tiempo (lluvia, viento o calma), y cada pez cuenta para quien lo mata. Arriba se ven
  los puntos de cada uno, y al volver al muelle, quién ganó. El juego espera a los invitados que van llegando; si alguien sigue en el muelle sin aceptar, espera 20 segundos y
  empieza sin él (aún puede entrar a mitad, con el tiempo que quede). También se puede jugar solo, como siempre. El
  premio y las entradas del diario son de cada personaje, con sus puntos.
- **El nombre del compañero ya no desaparece** mientras usa herramientas como la caña: la pose, el anzuelo y el sedal ya
  se veían, pero el nombre se ocultaba.
- **Menos tirones en salas grandes.** Tres funciones del coop volvían a revisar la sala entera cada 2 segundos, en el
  mismo frame; en el muelle de la bahía eso daba un pequeño tirón cada 2 segundos. Ahora revisan al entrar y luego
  casi nunca, cada una en un frame distinto.

## 0.59.0 (no salió sola, va incluida en la 0.61.0)

- **Sea of Sorrow.** El mod es ahora para la versión nueva del juego, la 1.1.33339; con la 1.0.30000 se apaga solo
  (actualiza el juego en Steam). La actualización cambió cómo muere Hornet (añadió la muerte por sal) y, sin este
  arreglo, nadie podía caer ni ser levantado.
- **Sal.** Quien cae por la sal (aguas y cascadas saladas) queda tendido en suelo seguro, fuera de la sal, y su
  compañero puede levantarlo sin meterse en ella.
- **Viajar juntos en submarino.** Cuando un compañero toma el submarino desde tu sala, te llega la invitación para ir
  también, como con la bestia campana y el tubo.
- El blasón del marinero, la caña (Linecaster) y sus cebos, las compras de la tienda de la bahía, los marcadores de los
  mapas de las islas y los dados de la taberna son de cada jugador, como el resto de su equipo. El resto del progreso de
  la bahía se comparte.
- En los mapas aparte de las islas ya no salen en cualquier sitio las marcas del mapa principal de los compañeros, y
  dentro del submarino el compañero se ve donde el juego pone el submarino en el mapa.
- **Viajar juntos en la lancha del barquero.** Cuando un compañero paga un viaje en lancha desde tu sala (o acepta la
  vuelta a la bahía), te llega la invitación para ir también, gratis y por la misma llegada en bote.
- **Las partículas de la sala salen en el mismo sitio en todas las pantallas:** burbujas, polvo, esporas y gotas del
  ambiente, y también los efectos de un solo disparo de la sala y de los enemigos. Antes cada PC las sacaba a su aire
  (las burbujas grandes de las cuevas de la bahía salían en sitios distintos).
- **Kelp (Bay_Cave_11):** su explosión de sal se ve también en el PC que no lo mueve, en el mismo sitio y a la vez. Lo
  mismo vale para cualquier jefe que suelte un efecto aparte y lo encienda un instante después.
- **Ángel Azul (Bay_Cave_10):** su lente persigue en todas las pantallas al jugador al que apunta el jefe. Antes iba en
  cada PC a por su propia Hornet y atrapaba a todos a la vez, aunque estuvieran lejos.
- Los dados de la taberna avisan a los demás de la sala de cada ronda, como los del peregrino.
- Una palanca que acciona un compañero queda girada hacia el lado en que la golpeó (la actualización guarda ese lado).
- **Gaviota gigante:** su rugido al llamar a las gaviotas pequeñas se ve también en el PC que no la mueve.
- Lo que cae al agua de la taberna ya no vuelve a salpicar en el otro PC (allí ese chapoteo fallaba con un error): cada
  PC salpica con lo que cae en su propia agua.
- **Asalto pirata de Bay_01:** los cañonazos que caen al agua alrededor del muelle salen en el mismo sitio y a la vez en
  todas las pantallas (cada PC elegía los suyos al azar).
- **Capitán pirata:** acercarse a él en plena pelea ya no lo pasa a tu PC como si quisieras hablarle (lleva dentro sus
  charlas del final, apagadas), lo que cortaba su ataque.
- **Final del asalto pirata:** cuando un jugador habla con el capitán vencido, en las otras pantallas también se levanta,
  salta lejos y la batalla termina. Antes se quedaba de rodillas para siempre en las demás y la sala seguía en pelea.
- **Pelea final contra el capitán pirata:** su charla de inicio espera a que lleguen todos, como las demás peleas de
  jefe. Antes empezaba con un jugador todavía abajo en el submarino, y el mar que sube con la pelea lo dejaba bajo el
  agua y con la pantalla a oscuras. La charla sale en la pantalla de quien llegó, aunque el capitán lo moviera el otro
  PC, y el turno de ataque ya no se lo lleva a mitad de la charla (antes salía dos veces).
- **Cada uno consigue su blasón del marinero mejorado.** Enlazarlo tras la pelea final era de un solo jugador: la misión
  quedaba terminada para todos y el otro ya no podía conseguirlo. Ahora es de cada personaje.
- **La isla del capitán es la misma para los dos.** Su estado depende del personaje: hundida para quien ya tiene el
  blasón y con tormenta para quien no. Antes cada jugador veía una isla distinta en la misma sala: uno caía al mar donde
  el otro tenía suelo y, tras caer los dos, cada uno reaparecía en un sitio. Mientras estén juntos, la isla sigue en
  tormenta hasta que todos tengan el blasón.
- **Pelea final contra el capitán:** empieza aunque el capitán lo mueva el PC que no lo tenía al cargar la sala, y el muro
  de la intro se quita en todas las pantallas (antes uno no podía pasar a la derecha). La intro ya no empieza otra vez en
  el PC que no mueve al capitán.
- Un enemigo que el PC que lo mueve no tiene en su sala (otro estado de la sala) pasa a quien sí lo tiene; antes se
  escondía en todas las pantallas.
- Ya no sale «Waiting for … for the scene» por animaciones de la propia Hornet.
- El panel ya no muestra «en un banco» a un compañero que habla con alguien o que nada: ahora solo sale si de verdad
  está sentado en un banco. Un compañero que nada junto a un banco ya no se queda clavado en el agua.
- **Comienzo de Sea of Sorrow:** enlazar en el santuario de la capilla espera a que estén todos a su lado, y los arpones
  llevan a todos a la vez con los piratas. Antes solo se iba quien enlazaba y el compañero se quedaba en la capilla.
- **Los dirigibles se mueven igual en todas las pantallas** (Bay_Armada y los demás): siguen el reloj de la partida. Un
  compañero de pie en una cubierta se queda en ella en vez de ir a saltitos. Antes cada PC movía los suyos, que se
  paraban fuera de la pantalla, y se iban separando.
- **El mar que sube en la isla del capitán es el mismo para todos.** Empieza cuando todos llegaron a la franja donde
  arranca (antes empezaba con un compañero aún en el submarino, que se ahogaba). Sube a la misma altura en todas las
  pantallas, solo corre cuando todos están arriba a la izquierda, y si alguien se ahoga vuelve a bajar para todos, como
  jugando solo. Si llegó arriba antes de la pelea con alguien todavía abajo, vuelve a bajar para que pueda subir.

## 0.58.0 (no salió sola, va incluida en la 0.61.0)

- **Levantar desde el agua.** Nadando, el juego no deja hacer bind, así que un compañero caído que se hundió en un
  estanque solo se levantaba en un banco. Ahora, mantener Enlazar nadando a su lado lo levanta, con el mismo tiempo y la
  misma seda que el bind.
- Sin tirones al aparecer un compañero: la primera vez, dibujar su nombre tardaba entre 70 y 400 ms. Ahora sus letras
  se preparan mientras carga la sala.
- Menos tirones en las peleas con oleadas: lo que crean los enemigos de otro PC se busca en las piscinas del juego, y
  unas búsquedas que tardaban de 20 a 100 ms la primera vez en una sala ahora son inmediatas.
- En pantallas más anchas que 16:9 (21:9, 32:9), la vida de los compañeros, los avisos y el resto del HUD del mod
  quedan dentro de la misma zona 16:9 que el HUD del juego, y no en los bordes. Revisado también en 4:3, 16:10, 720p y
  1080p.
- Probado con tres jugadores: levantar, invitaciones de viaje, personajes de los invitados guardados aparte y una pelea
  de jefe con los enemigos pasando entre los tres PC.
- **Paquetes para macOS y Linux.** `SilksongCoop-<versión>-macOS.zip` y `-Linux.zip` llevan la release oficial de
  BepInEx de cada sistema y un instalador (`Install SilksongCoop.command` en macOS, `install.sh` en Linux y Steam Deck)
  que busca el juego, comprueba el paquete, instala el mod junto al juego y te dice la opción de lanzamiento de Steam
  (`./run_bepinex.sh %command%`); `--uninstall` lo quita. En macOS y Linux el mod se activa cuando el juego dice ser la
  versión 1.0.30000, porque sus archivos no son los de Windows. Nadie los ha probado todavía en un Mac o un PC con Linux
  de verdad. Con Proton, el paquete de Windows y la opción de lanzamiento `WINEDLLOVERRIDES="winhttp=n,b" %command%`.
- El registro también quita la carpeta personal de las rutas de macOS y Linux.

- **Quien vuelve a una pelea ve la vida real del jefe.** Al entrar en una sala donde ya se pelea, la vida de los
  enemigos y el estado de los jefes con varias partes llegaban antes de que el juego terminara de cargar la sala y se
  perdían: hasta 10 s con el jefe «curado» y la barra llena. Ahora se repiten al terminar de cargar.
- Los jefes que repiten un mismo movimiento dos veces seguidas lo repiten también en la pantalla de los demás.
- Lo que crea un jefe (campanas, hilos…) lo sigue moviendo el PC que lo creó hasta que termina, aunque el jefe cambie
  de turno o el que lo movía se vaya: ya no quedan campanas subiendo sin fin ni campanas que solo ve un jugador.
- Al entrar en una sala con alguien dentro, los enemigos esperan a saber quién los mueve antes de arrancar (como mucho
  2 s): ya no se mueven por su cuenta un momento ni se pierde lo que mates ahí. Si la respuesta llega más tarde, los
  enemigos pasan entonces a quien los mueve.
- La copia de seguridad que se hace cuando un amigo llega con menos progreso ya no congela al anfitrión: se hace en
  segundo plano.
- Si la partida se corta antes de recibir la recompensa de una misión de grupo, ya no se pierde: el anfitrión te la da
  al volver.
- Si dos jugadores usan Enlazar a la vez sobre el mismo caído, el que llega segundo recupera también la seda gastada. Y
  Enlazar ya no apunta a un caído al que otro está levantando.
- Los subtítulos de dos compañeros que hablan a la vez ya no se borran uno al otro.
- **La caravana de las pulgas se va en todas las pantallas.** Al despedirla, solo desaparecía en el PC de quien hablaba
  con su jefe; los demás la seguían viendo, con su banco. Ahora se va también para los que están en la sala, con el
  mismo fundido, y si quien habló viajó con ella, los demás pueden ir también desde la pausa («Viajar también»).
- **Los duelos con Pinstress y Garmond, bien en todos los PC.** Después de una pelea anulada, quien se acercaba a
  Pinstress no podía hablarle si la llevaba otro PC, y si lo intentaba se quedaba trabado en la oferta. Ahora quien está
  a su lado puede hablarle siempre. Al ganarle, desaparecía en los demás PC; ahora todos la ven derrotada y sentada, y
  cada uno le habla para cobrar su recompensa. Mientras un compañero cobra la suya, sigue en la sala para los demás, y si
  le habla un compañero también se despierta en tu pantalla.
- **Entrar justo durante un guardado.** Quien entraba en el mundo en el mismo momento del guardado automático podía
  quedarse en el título sin entrar ni salir, y el archivo del mundo podía guardarse dañado. Ya no pasa, y si el mundo
  llega dañado, se avisa en vez de quedarse esperando.
- **Chocar la aguja con el ataque de un enemigo que lleva otro PC** dispara allí las mismas reacciones del choque que en
  el juego, y no solo la parada.
- **Entrar mientras el anfitrión está en una memoria.** Quien entraba veía «La partida está en marcha: entrando...» sin
  saber por qué no pasaba nada. Ahora ve que espera el mundo del anfitrión y que llegará cuando salga de la memoria, y el
  anfitrión recibe un aviso de quién espera (al momento y cada minuto). Tampoco se ofrece «Estoy listo», que ahí no
  hacía nada.
- Los textos para levantar a un caído usan el nombre que da el juego al bind en cada idioma («Enlazar», «Binden»,
  «Tisser»…) en vez de «bind».
- Romper escenario, cofres o depósitos de rosarios de otro jugador ya no hace vibrar tu mando.
- Más controles contra trampas: el anfitrión rechaza levantar a alguien desde lejos, romper capullos de otra sala,
  abrir cerraduras de otra sala o ya abiertas, y recompensas de misiones que no están terminadas.
- Arreglos internos: los sonidos de los compañeros se borran al salir de la partida, las copias del dibujo del
  compañero ya no se confunden con la Hornet de verdad, y buscar lo que crean los enemigos ya no da tirones en plena
  pelea.

## 0.56.0 (no salió sola, va incluida en la 0.61.0)

- **Se acabó el tirón cada 2 segundos.** Cuatro funciones del coop buscaban objetos en toda la sala a la vez cada 2 s
  (20–30 ms en un solo cuadro, un cuadro perdido a 60 fps). Ahora el propio juego le avisa al mod cuando aparecen esos
  objetos y no se busca nada.
- El anfitrión ya no se congela 60–90 ms cada vez que entra alguien: el mundo para el que llega se prepara en segundo
  plano, como los guardados del juego. Si eso falla, se prepara como antes para que entre igual.
- Los orbes de memoria recogidos en Clover_18 y Clover_19 ya se comparten: antes, lo que recogía un invitado ahí no
  llegaba al mundo y se perdía al volver a entrar. Si dos jugadores recogen orbes distintos a la vez, cuentan los dos.
  (Protocolo 30: todos necesitan esta versión.)
- Las puertas de canción de los tejedores ya no se abren y se cierran sin parar en la pantalla de quien está lejos
  mientras un compañero toca el Needolin junto a ellas: siguen abiertas mientras quede alguien cerca y se cierran cuando
  se van todos.
- El registro ya no dice que un jugador «murió» cuando solo se sentó en un banco (descansar también hace volver lo que
  vuelve al morir, como en el juego).
- La línea de red que el registro escribe cada minuto dice también cuántos paquetes se perdieron al recibir y cuántos
  mensajes hubo que reenviar: así un reporte de lag muestra si la conexión perdía paquetes.

## 0.55.0 (no salió sola, va incluida en la 0.61.0)

- Cancelar la reconexión con «volver» del mando o del teclado ya no abre también «¿Salir del juego?», y el título vuelve
  a tener un botón elegido para seguir con el mando.
- Los botones de ancho fijo encogen de verdad el texto largo: en alemán, la etiqueta de un mundo guardado con una versión
  más nueva del mod se montaba sobre «Copias».
- Los subtítulos de los compañeros van más abajo y ya no tapan a las Hornets.
- El aviso de mod apagado usa la letra de los textos del juego.
- En alemán, la segunda línea del botón de Discord ya no pasa por encima del logo.
- La presencia de Steam del invitado ya no muestra «0/4» antes de entrar al mundo.
- El registro dice «del host» en lugar de «de el host» y la revisión de parches al arrancar está al día.

## 0.54.0 (no salió sola, va incluida en la 0.61.0)

- **La primera vez que pausas en una partida coop, un aviso dice que el juego no se detiene**: tu Hornet sigue en el
  mundo. El panel Multijugador del invitado también lo dice al pie. Si el anfitrión activó «La pausa para el juego», no
  sale ninguno.
- **Si el mod se apagó solo** porque la versión del juego aún no está comprobada, ahora lo dice el título.
- **Los nombres repetidos llevan un número:** si dos jugadores se llaman «Hornet», el que entra después es «Hornet 2».
- Los avisos y subtítulos del mod quedan dentro de la imagen del juego en ventanas que no son 16:9, y los informativos
  esperan mientras el mapa, el inventario o una cinemática esconden el HUD. Un aviso y el subtítulo de un compañero ya no
  se pisan.
- El resumen de la partida sale siempre al salir, después del aviso de desconexión, aunque los avisos estén apagados.
- La sala de espera dice que la partida empezó solo cuando el mundo cargó de verdad.
- Los botones de ancho fijo encogen el texto en vez de salirse (alemán, ruso, francés).
- La presencia de Steam muestra el tope real de jugadores de la partida.
- Los nombres en chino, japonés o coreano cerca del largo máximo ya no impiden unirse.
- El instalador ya no dice que abras el juego desde Steam y avisa si hay otro mod cooperativo (SSMP, SilklessCoop). El
  README y las guías del instalador ya no proponen abrir puertos: por internet, Steam o un programa de red local virtual.
  El README explica la búsqueda de versiones y cómo apagarla, añade «lag» y «otros mods coop» a la tabla de problemas y
  escribe la fecha del DLC sin ambigüedad. La plantilla de issues pide la copia limpia del registro.

## 0.53.0 (no salió sola, va incluida en la 0.61.0)

- **Reconexión automática:** si un invitado pierde la conexión con el anfitrión por un corte de red, el juego vuelve al
  título e intenta entrar otra vez solo, hasta 12 veces, con un aviso («Reconectando con el host (intento N de 12)...
  Esc para cancelar»). Vuelves con tu personaje, al mundo del anfitrión. Esc, o abrir el menú Multijugador, lo cancela.
  Nunca reintenta si la partida se cerró a propósito, tras una expulsión ni con un código o una versión distintos.
- Cuando alguien vuelve antes de que su conexión vieja se cortara por tiempo, el anfitrión la suelta al momento: ya no se
  le ve dos veces durante medio minuto.
- Por Steam, un invitado que entró desde la sala del anfitrión también puede volver aunque no sea su amigo.
- Protocolo de red 29 (todos necesitan la misma versión).

## 0.52.0 (no salió sola, va incluida en la 0.61.0)

- **La lista de amigos de Steam ya no deja sacar nada del código de partida:** los que juegan juntos se agrupan con un
  identificador al azar que inventa el anfitrión, sin relación con el código.
- **Expulsar a alguien vale aunque se cambie el nombre:** el anfitrión también recuerda desde dónde se conectó, durante
  esa partida.
- **Transferencias grandes más seguras** (mundos, personajes, skins): cada tipo tiene su propio tope de tamaño, los
  trozos repetidos se ignoran y una transferencia solo termina cuando llegaron todos sus trozos.
- **Las skins de los demás** solo pasan por el lector de imágenes propio del mod, que lo comprueba todo; hay un tope de
  memoria para todas las skins de la partida y un paquete roto no puede hacer que tu PC reserve mucha memoria. Si una
  imagen de tu skin está en un formato que tus amigos no pueden ver (16 bits, entrelazada o en escala de grises), el
  registro lo dice: guárdala como PNG de 8 bits.
- Una posición del compañero que llega rota se ignora, en vez de sacar a su Hornet de la sala.
- El anfitrión guarda el personaje de un invitado como mucho cada 3 segundos; uno que llega antes se guarda justo
  después, nunca se pierde.
- Los cambios de sala de cada jugador se comprueban y se limitan, y las salas vacías ya no se acumulan en el anfitrión.
- Un error en un mensaje que el anfitrión se manda a sí mismo ya no rompe el método del juego que lo envió.
- El registro lleva el protocolo de red en la cabecera, apunta una vez los mensajes desconocidos, tapa el código de
  partida también escrito sin guion y ya no tapa las versiones de BepInEx y HarmonyX como si fueran direcciones IP.
- Protocolo de red 29 (todos necesitan la misma versión).

## 0.51.0 (no salió sola, va incluida en la 0.61.0)

- **«Deshacer la última restauración»** en las copias de un mundo: deja el mundo como estaba justo antes de la última
  restauración.
- **«Personajes»** en las copias de un mundo, para cuando alguien reinstaló el juego y le tocó un personaje nuevo:
  - **«Es mío»**: el anfitrión se queda con ese personaje, y el que tenía pasa a la lista;
  - **«Para el próximo que entre sin personaje»**: se lo queda el próximo amigo que entre sin personaje propio (o con
    uno casi nuevo).
- **Restaurar es más seguro:**
  - si no se puede hacer la copia «antes de restaurar», no se restaura nada y el menú lo dice;
  - la copia que se restaura nunca se borra para hacer sitio;
  - si una restauración falla a mitad, el mundo vuelve a como estaba.
- **Tu avance como invitado ya no se pierde si se cierra el juego del anfitrión:** si tu personaje no le llega, se
  guarda en tu PC y se le manda la próxima vez que entres en su mundo.
- **Aviso cuando el PC del anfitrión no puede guardar el mundo en el disco** (disco lleno, sin permisos), en vez de
  solo una línea en el registro.
- **Cerrar el juego en plena pelea, en un fundido o en una memoria** conserva el último guardado bueno en vez de
  guardar el mundo a medias. Cerrar dos veces seguidas guarda una sola vez.
- Los mundos y los personajes llevan una versión de formato: un mundo guardado con una versión más nueva del mod se
  muestra así y no se abre, en vez de leerse mal.
- Las líneas largas del menú «Hostear una partida» ya no se cortan.
- Todos los textos traducidos a los idiomas del juego.
- Protocolo de red 28 (todos necesitan la misma versión).

## 0.50.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: golpes que no hacían nada** cuando un enemigo pasaba de un jugador al otro justo al pegarle. Ahora el
  golpe cuenta.
- **«Ir a su lado» te lleva junto a tu compañero**, donde está, y no al último sitio seguro de la sala. Dice que no si
  tu compañero ha caído o está cambiando de sala, y no se puede volver a pedir mientras esperas la respuesta.
- **Arreglado: regalo doble de rosarios** al pulsar «Dar rosarios» dos veces seguidas. Ahora se espera a que llegue el
  primero.
- **Arreglado: entrar en una pelea de jefe ya empezada** (como las campanas de la Viuda): los ataques que lleva la sala
  coinciden desde que entras.
- **Aros que suben por un riel, con dos colgados:** el aro ya no baja cuando uno se suelta y el otro sigue colgado, y
  sí baja si alguien sale de la sala colgado de él.
- **Ascensores:**
  - si dos jugadores llaman al mismo ascensor a pisos distintos a la vez, va adonde lo mandó el primero de la sala, en
    las dos pantallas;
  - al entrar en una sala, el ascensor está donde lo tiene el primero de la sala;
  - montada en un ascensor, ya no da un salto cuando llega dónde lo tiene tu compañero.
- **Ascensores de la mina** (las plataformas de los muelles de lava y parecidos): un compañero caído o que ya se fue
  no impide que el ascensor venga a buscarte.
- **Tu compañero se para donde se para:** su personaje ya no se desliza un poco más allá del sitio donde se detuvo.

## 0.49.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: los flotadores de púas mostraban púas distintas en cada pantalla** al entrar en una sala (por ejemplo,
  seis en una y cuatro en la otra) hasta su primera tanda. Ahora las dos pantallas muestran las mismas desde el
  principio.
- **Arreglado: púas de más en un flotador de púas** cuando quien lo movía salía de la sala a mitad de una tanda. Ahora
  la tanda sigue como habría seguido y el flotador repone las de siempre.
- **Arreglado: enemigos escondidos que no salían al pasar tu compañero.** Los que esperan enterrados o dormidos a que
  te acerques (como el peregrino que salta del suelo junto a los flotadores de púas) solo salían por quien los
  controlaba; si pasaba el otro jugador, seguían escondidos. Ahora salen por cualquiera de los dos.

## 0.48.0 (no salió sola, va incluida en la 0.61.0)

- **Recompensas de las misiones que se entregaron sin ti.** Si el grupo termina una misión mientras no estás conectado,
  al volver a entrar recibes su recompensa.
- **Arreglado: el ascensor cerrado de Bellhart** (el que se abre con la placa) seguía cerrado en la pantalla del
  compañero. Ahora se abre para todos, también para quien entra después.
- **Copias de seguridad que se restauran desde el menú.** En «Hostear una partida» cada mundo tiene «Copias»: la lista dice la fecha,
  las horas de juego y quién estaba, y cada copia muestra cómo iba cada personaje (máscaras, seda, aguja, habilidades,
  herramientas, rosarios). Se puede devolver el mundo entero o solo un personaje a esa copia; lo de antes se guarda en
  otra copia, por si te arrepientes. Se guardan las últimas de cada sesión y una por día.
- **Copia de rescate:** si un personaje llega al anfitrión con menos progreso que el que tenía guardado (menos máscaras,
  habilidades, herramientas…), lo anterior se guarda aparte, sale un aviso y se puede recuperar desde «Copias».
- **Cerrar el juego como anfitrión guarda el mundo** también cuando juegas solo.
- **Menos tirones:**
  - al entrar un amigo, el anfitrión ya no se congela casi un segundo mientras le prepara el mundo;
  - al cargar el mundo ya no hay un parón de más de 1 s;
  - en las salas oscuras con un compañero ya no se congela hasta 3 s la primera vez;
  - el mod ya no busca una y otra vez lo que no está en la sala;
  - la lava compartida se mueve suave.
- **Arreglado:** si un dato del mundo con muchos valores (como las misiones) quedaba distinto en un invitado, ya no
  seguía así hasta volver a entrar: el anfitrión se lo manda entero.
- **Arreglado:** en la lista de mundos de «Hostear una partida», el nombre largo de un mundo se montaba sobre el botón «Copias».
- El registro dice cuánto de cada tirón es del mod y qué parte del mod tarda, para encontrar el lag en cada PC.
- Protocolo de red 27 (todos necesitan la misma versión).

## 0.47.0 (no salió sola, va incluida en la 0.61.0)

- **La misión de la Costurera (la capa) es de cada jugador.** Antes, si la entregaba un compañero, a ti te salía
  terminada, la Costurera ya no te la pedía y te quedabas sin capa. Ahora cada uno la acepta, junta sus núcleos y la
  entrega para recibir su capa. Si en tu partida ya la entregó otro y no tienes la capa, vuelve a salirte aceptada:
  llévale los núcleos a la Costurera. Las demás misiones siguen siendo del grupo.
- **Arreglado: recompensas que solo recibía quien entregaba la misión.** Algunas recompensas las da el personaje al
  entregar y no la misión: la primera mejora de la aguja del herrero de Bellhart, la herramienta del Druida, la del
  Caballero de la Canción, la pieza de carrete de Sherma y la llave de la casa de Bellhart. Ahora las reciben todos. Si
  un compañero cambia en el Druida la herramienta por la mejorada, tú también la recibes.
- **Arreglado: las misiones que cambiaba el anfitrión no llegaban al invitado hasta volver a entrar.** Pasaba lo mismo
  con otros datos del mundo de ese tipo (rumores, recuerdos entregados). Ahora llegan al momento.
- Protocolo de red 26 (todos necesitan la misma versión).

## 0.46.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: golpes que no hacían daño y enemigos que no herían al compañero al atravesarlos.** Cuando un enemigo se
  esconde, esquiva o sale del suelo, el juego lo cambia de capa de física; en la pantalla del compañero se quedaba en la
  anterior y los ataques y el contacto lo atravesaban (Lace, los bichos calavera). Ahora la capa de cada enemigo viaja
  con él.
- **Arreglado: los flotadores de púas solo disparaban para quien perseguían.** En las demás pantallas sus púas no
  salían o no disparaban. Ahora aparecen, disparan y se clavan en el mismo sitio en todas, y la púa que rompe uno se
  rompe también para los demás (la pieza de la misión solo la recibe quien la rompió).
- **Arreglado: la campana de las estaciones de Bellway.** Si la pagaba un compañero, en tu pantalla se quedaba sin
  sonar: ahora sube el mapa, se abre el suelo y se puede llamar a la Bestia Campana también ahí.
- **Arreglado: los ascensores de plataforma de los muelles de lava** (y los demás del mismo tipo) iban solos hacia cada
  jugador. Ahora un viaje pasa en todas las pantallas, y el ascensor ya no se va a buscar a uno mientras el otro está
  encima o esperándolo junto a él en su piso.
- **Arreglado: tirones al entrar en salas con escenario que se rompe.** Buscar el escenario de la sala tardaba hasta
  90 ms en un solo cuadro; ahora se reparte en varios.
- Protocolo de red 25 (todos necesitan la misma versión).

## 0.45.0 (no salió sola, va incluida en la 0.61.0)

- **Los enemigos cambian antes al jugador más cercano.** Un enemigo cambia de objetivo tras 1,5 s con alguien
  claramente más cerca (eran 5 s), y en los que caminan por el suelo la altura cuenta el doble: quien sube a una
  plataforma ya no se queda con su atención mientras su compañero está al lado. Los jefes siguen con sus turnos.

## 0.44.1 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: el anfitrión daba un tirón cada 30 segundos.** Convertir el mundo entero en texto para guardarlo tardaba
  50-70 ms en el hilo del juego (más en un PC lento) cada vez que llegaba el personaje de un invitado. Ahora se hace en
  segundo plano, como guarda el juego sus partidas: medido: 4-11 ms en el juego y ningún tirón de más de
  40 ms en un minuto entero.
- El registro dice si cada tirón vino con una limpieza de memoria o con un guardado.
- Mismo protocolo de red que la 0.44.0 (24): la 0.44.0 y la 0.44.1 pueden jugar juntas.

## 0.44.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: los enemigos que se esconden no le hacían daño al compañero.** Las calaveras de hueso (y cualquier
  enemigo cuyo daño se apaga al esconderse o enterrarse y se enciende al salir) solo herían al jugador cuyo PC las
  mueve: en las otras pantallas se quedaban con el daño 0 de «escondidas». Ahora el daño de cada enemigo viaja con él.
- **Arreglado: proyectiles sin gravedad en las otras pantallas.** La bola de hierba del peregrino escupidor de musgo (y
  otros disparos que reciben su gravedad en el mismo momento de lanzarlos) subía recta en la pantalla del compañero y
  nunca le daba.
- **Arreglado: tirones cada 30 segundos.** Guardar el mundo y el personaje de cada invitado (cada 30 s) escribía en el
  disco en el hilo del juego: un tirón de una décima de segundo o más en un disco lento. Ahora el disco se escribe en
  segundo plano (al cerrar el juego se espera a que termine).
- **Arreglado: ráfaga de mensajes con alguien caído.** Con un jugador caído, una zona de la sala que hace girar a un
  enemigo (los pinchos de Fondo de Huesos) contaba como escena y se avisaba a la sala 50 veces por segundo.
- El registro marca cada tirón de más de 40 ms con su hora, y cada guardado dice cuánto tardó.
- Protocolo de red 24 (todos necesitan la misma versión).

## 0.43.0 (no salió sola, va incluida en la 0.61.0)

- **Nuevo: sala de espera.** Desde el menú del título el anfitrión abre una partida: al elegir un mundo ya no se
  carga de golpe, se abre una sala donde ve el código, cambia las opciones de la partida (los mismos grupos que en la
  pausa, guardadas en ese mundo) y ve quién entró, quién está listo y el ping de cada uno. Los amigos entran con el código (o por Steam) y
  pulsan *Estoy listo*. Cuando el anfitrión pulsa *Empezar* (si alguien no está listo, avisa una vez y empieza a la
  segunda pulsación), todos cargan la partida y aparecen junto al anfitrión. *Volver* cierra la sala para el
  anfitrión y saca de ella al invitado.
- **Nuevo: entrar después.** Con la partida en marcha se puede seguir entrando con el mismo código, y la sala avisa de
  que ya empezó: quien llega tarde, quien se cayó o quien cerró el juego entra y el mod lo lleva a la sala y al punto
  del anfitrión en cuanto puede jugar (tras el prólogo, si su personaje es nuevo). El ajuste del anfitrión «Ir con un
  compañero» no afecta a esta llegada. Nadie tiene que parar ni volver al título.
- Protocolo de red 23 (todos necesitan la misma versión): mensajes 127 y 128 de la sala.

## 0.42.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: tras hablar con Shakra, el compañero se quedaba sin poder moverse.** Su encuentro ya no se repite en el
  otro PC, porque la charla solo la tiene quien habla con ella. Además, si una escena que empezó otro jugador termina
  en tu PC sin devolverte el control, a los pocos segundos lo recuperas.
- **Arreglado: tras la escena del prólogo en que Hornet anda débil, el compañero no golpeaba ni recibía golpes** y
  tenía la cámara fija muy abajo. Esa escena ya no se repite en el otro PC: es solo de quien vive el prólogo. Lo mismo
  con todas las zonas en que Hornet se va desmayando: ya no esperan al compañero ni lo llevan allí.
- **Arreglado: caído en una zona oscura no veías a tu compañero** hasta que llegaba a una parte con luz. Mientras lo
  miras, la oscuridad es la de la zona donde está él. Y el agujero de luz alrededor de cada compañero también sale en
  las zonas oscuras de una sala clara, no solo en las salas oscuras.
- **Arreglado: al pasarle el mundo a un amigo para que lo hospede, el que antes hospedaba empezaba de cero** con la
  cinemática del inicio, y el amigo jugaba con su personaje. Cada mundo recuerda quién lo hospeda: si lo abre otro, cada
  uno sigue con su personaje. En un mundo que ya pasó por esto, el que lo hospedaba recupera su personaje al unirse.
- **Arreglado: si te tumbaban mientras te levantabas, te quedabas de pie sin poder moverte.** Además, la invulnerabilidad
  al levantarte dura al menos lo que tarda la animación.
- **Las escenas en que se gana una habilidad son de cada uno**: los santuarios de la Tejedora (como el de la Lanza
  sedeña), los de los blasones y el hechizo de la Cuna ya no llevan a tu compañero al santuario ni le quitan el control.
- **Arreglado: las campanas que lanza la Bestia Campana aparecían a mitad del recorrido** en el PC que no mueve al
  jefe. Lo que lanzan los jefes (campanas, rocas, lanzas…) se ve todo el camino.
- **Arreglado: si rompías el capullo del anfitrión más de una vez, no lo recuperaba** y su capullo seguía ahí para
  romperlo otra vez. Solo funcionaba la primera vez de cada partida.
- **Arreglado: el aviso de polvo de las campanas que caen de la Bestia Campana salía donde no caían** en el PC que no
  mueve al jefe.
- **Arreglado: con la pausa abierta, Hornet seguía deslizándose** si iba corriendo (en coop la pausa no para el juego).
  Ahora se para en seco.
- **Arreglado: las trampas, las plataformas que caen o se desmoronan y los puentes que se rompen solo se movían en el
  PC de quien los activaba.** Ahora se animan en todos a la vez.
- **Arreglado: al romper los hilos de un santuario de campana, en el otro PC seguían ahí.**
- **Arreglado: los bancos que se pagan cada vez para sentarse solo se daban la vuelta en el PC de quien pagaba**, y en el
  otro su compañero se sentaba en el aire. Ahora se dan la vuelta en todos, se ve al compañero sentado y vuelven a ser
  máquina de peaje a la vez. Mientras está abierto, otro jugador también puede sentarse. Los bancos con campana que se
  compran una vez ya se abrían para todos.
- **Arreglado: al pagar un tubo de viaje, en el PC del compañero seguía cerrado** y podía volver a pagarlo. Ahora se abre
  con su animación en todos.
- **Arreglado: si dos jugadores tenían abierto a la vez el «¿pagar?» de un banco o un tubo, o el «¿usar llave?» de una
  cerradura, el segundo pagaba otra vez lo que ya estaba abierto.** Ahora, cuando uno paga, al otro se le cierra el cuadro
  sin cobrarle, recupera el control y lo ve abrirse.
- **Con la tienda abierta ya no se puede pagar lo del mundo que acaba de comprar un compañero** (como los muebles de
  Bellhart): sale el aviso «Un compañero ya lo compró».
- **Arreglado: un puente que rompía tu compañero desaparecía de golpe en tu PC** en vez de caer.
- **Arreglado: cuando tu compañero rompía las lianas de seda que tapan a la Bestia Campana, en tu PC seguían ahí** aunque
  la pelea empezaba. Ahora se rompen en los dos y la pelea empieza con su título en los dos.
- **Arreglado: los cables trampa (los que sueltan una trampa al tocarlos o cortarlos) solo saltaban en el PC de quien
  los tocaba.** Ahora saltan en todos los de la sala.
- **Las palancas que acciona tu compañero se mueven también en tu pantalla**, y la puerta, reja o atajo que abren se abre
  con su animación, no aparece ya abierta de golpe. Si la acciona cuando no estás en la sala, al entrar la encuentras
  abierta.
- **Menos esperas al compañero**: siguen siendo de todos las peleas de jefe, las escenas de historia y los recuerdos,
  pero los despertares de enemigos o personajes sueltos (pulgas, eruditos, faroles…), los fragmentos de máscara, la
  mejora de blasones, las charlas con un personaje y la carrera del Maestro de esprint son de cada uno: ya no llevan a
  tu compañero allí ni le quitan el control.
- **El mando vibra solo con tus golpes**, no con los de tu compañero.
- **Los subtítulos de la charla de tu compañero no salen mientras hablas con alguien**, tampoco entre dos charlas
  seguidas de la misma NPC.
- **El registro anota cada minuto el ping, los fps y los tirones de más de 100 ms**, con la sala en que pasan, para
  poder ver de dónde viene el lag si vuelve a salir. También anota la espera más larga a los datos de un compañero y
  cada aviso de conexión que sale en pantalla (ping alto, conexión inestable, sin conexión) con lo que duró. Las cargas
  de sala ya no cuentan como tirones.
- El registro ya no avisa de congelones que no pasaron: la duración de cada cuadro se mide con un reloj real, porque el
  reloj del juego se puede quedar quieto unos segundos con el PC ocupado (por ejemplo, mientras se prepara una skin) y
  luego ponerse al día de golpe.
- «Vida de los jefes» admite **4×**.
- «Seda para revivir» vale **6** por defecto (antes 9).

## 0.41.0 (no salió sola, va incluida en la 0.61.0)

- **Instalador: restos de un BepInEx viejo** (`winhttp.dll`, `doorstop_config.ini` y `.doorstop_version` sin la carpeta
  `BepInEx`) ya no impiden instalar: el instalador los cambia por su BepInEx. Antes decía que había «otro cargador de
  mods» y había que borrarlos a mano.
- Cuando el instalador encuentra otro cargador de mods, ahora dice cuál: MelonLoader, BepInEx 6 o los archivos exactos.

## 0.40.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: los aros que abren una reja al colgarse** se ven bajar en todas las pantallas. Antes, en la del compañero,
  el aro aparecía abajo y la reja abierta de golpe; ahora baja a la vez, tiembla la cámara y la reja se abre con su
  animación.
- **Arreglado: el aro ascensor** sube y baja en todas las pantallas cuando alguien se cuelga. Antes, en la del compañero,
  el aro se quedaba abajo y Hornet subía sola.
- **Arreglado: los aros que suben por un riel** al colgarse suben y bajan en todas las pantallas.
- **Arreglado: las norias con aros** (y otras piezas que giran o van y vienen y con las que se choca) están en el mismo
  punto en todas las pantallas. Antes cada una giraba a su ritmo y el compañero colgaba de un aro que aquí estaba en otro
  sitio.

## 0.39.0 (no salió sola, va incluida en la 0.61.0)

- **Instalador para Windows** (`SilksongCoop Setup.exe`): busca la carpeta del juego, pone BepInEx si falta, instala o
  actualiza el mod y lo desinstala dejando el juego como estaba. El paquete trae BepInEx oficial sin cambios, sus
  licencias y los SHA-256 de cada archivo.
- README nuevo en los dos idiomas: instalar, cómo jugar, ajustes de la partida, problemas frecuentes y estado de las
  pruebas.

## 0.38.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: la máquina de una cerradura que abre un compañero** (el ascensor del Distrito con la llave) se quedaba
  arriba y encendida en tu pantalla. Ahora se hunde con su animación, como en la de quien la abrió.
- **Arreglado: el menú de la pausa no cambiaba de idioma** si se cambiaba en plena partida. Ahora se rehace en el nuevo.
- **Arreglado: llamar a una NPC desde el escenario** (golpear el poste de Shakra) no funcionaba si la movía otro jugador.
  Ahora le llega a quien la mueve.
- **Arreglado: un invitado no podía hablar con una NPC que ofrece combate** (Shakra) si la movía otro jugador, ni
  aceptar su duelo. Ahora quien se acerca la toma y puede hablarle, y el turno de ataque no se la quita a mitad de la charla.
- **Arreglado: Shakra iba y venía sin parar** cuando un compañero estaba a su lado, y llegaba a golpearlo antes de
  ofrecer el duelo. Ahora llega y se queda esperando.
- **Los jefes que castigan la curación** (el guerrero del Coral, el Trampero) reaccionan también cuando se cura un
  compañero, no solo tu Hornet.
- La barra de jefe de una NPC que ofrece un combate (Shakra, Garmond) sale al empezar a pelear, no en cuanto llega, y con
  su nombre del diario.

## 0.37.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: un caído podía caer sin fin a través del suelo** si algo lo movía mientras estaba tendido (el rugido de un
  jefe). Ahora se queda donde cayó.
- **Arreglado: el vendedor de reliquias seguía escondido** en tu pantalla mientras un compañero hablaba con él. Ahora
  se pone de pie.
- **Arreglado: la hierba que corta un compañero sonaba dos veces** en tu pantalla. Ahora suena una vez, como la tuya.
- **Arreglado: un banco con campana que abría un compañero** quedaba bajado en tu pantalla (aunque se podía usar). Ahora
  sube con su animación para todos.
- **Los rosarios de un depósito que se vacía de un golpe** (una explosión) caen en el mismo sitio en todas las pantallas.
- **El mod habla todos los idiomas del juego**: además de español e inglés, francés, alemán, italiano, portugués de
  Brasil, ruso, japonés, coreano y chino (simplificado y tradicional). Sale en el idioma que tenga el juego.

## 0.36.0 (no salió sola, va incluida en la 0.61.0)

- **El robo de seda solo afecta a quien lo sufre.** Si una Doncella de la Canción pasa a otro jugador a mitad de la
  succión, el carrete del primero deja de drenar (antes se quedaba así) y empieza el del nuevo.
- **La lava que sube en el Abismo es la misma para todos**, a la misma altura, y espera en cada pared a que pase todo el
  grupo.
- **Las trampas de los cazadores funcionan para todos**: pisar una placa dispara la hoz o tira la jaula en todas las
  pantallas, y la jaula se rompe para todos cuando el compañero te libera. Arreglado: la jaula se quedaba parada «esperando
  al compañero».
- **Los fragmentos de máscara y de carrete son de cada uno**: cada jugador recoge el suyo, y se recuerda en su
  personaje.
- Las plantas de seda y lo demás que vuelve al morir ahora vuelve para todo el grupo.
- **Recompensas de misión para todos**: cuando un jugador entrega una misión, cada uno recibe la recompensa.
- **Lo que muere lejos se cobra al llegar**: si un compañero mata a un enemigo en una sala donde no estás, su botín te
  espera allí y cae donde murió cuando entras. Se guarda con el mundo, también si se cierra el juego.
- **El golpe fuerte a una roca de rosarios** la rompe para todos, con los rosarios en el mismo sitio (antes en el compañero
  no pasaba nada). Lo que sueltan los demás rompibles también cae igual en todas las pantallas.
- **Las plataformas de manivela** (las de pinchos de la Cuna y de las memorias) suben y bajan igual en todas las
  pantallas cuando alguien golpea la manivela.
- **Los combates que ofrece una NPC** (Pinstress, Shakra, Garmond) son para todo el grupo: quien caiga en la pelea
  reaparece junto a ella sin perder rosarios ni dejar capullo, como quien la aceptó (antes los demás volvían a su banco).
- **Los péndulos de pinchos y los chorros de vapor se mueven a la vez** en todas las pantallas, aunque llegues después.
- La oscuridad de los jefes, el cadáver de Lace y la espada de la Guerrera Gris, y las máquinas de las salas (como la de
  raciones de seda) se ven igual en todas las pantallas.
- **Arreglado: los enemigos ya muertos salían vivos**, quietos, a quien entraba después en la sala.
- **Arreglado: algunos datos del mundo podían salir distintos en un invitado** desde que entraba. Ahora el anfitrión los
  corrige solo.

## 0.35.0 (no salió sola, va incluida en la 0.61.0)

- **Los aros con cadena del arpón se balancean en todas las pantallas** cuando alguien se cuelga de ellos.
- **Las paredes de enredaderas y de ramas se cortan en todas las pantallas**, golpe a golpe, con su animación y sus
  partículas (antes, en la del compañero desaparecían de golpe). Lo mismo con las rocas con rosarios y las paredes de seda
  gruesa.
- **Arreglado: un enemigo que pasaba a perseguir a otro jugador** podía salir volando sin gravedad hasta perderse, o
  quedarse caminando a su lado sin atacarle. Ahora sigue igual que antes del cambio y ve a su nuevo objetivo.
- **Arreglado: el invitado podía quedarse sin máscaras ni seda en pantalla** al entrar en un mundo del acto 3 y salir de
  su despertar con el grupo. El HUD vuelve a salir solo.

## 0.34.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: al terminar una ronda de las pulgas** el que acababa primero se quedaba congelado esperando a que el otro
  entrara en su zona. Cada uno termina su ronda por su cuenta.
- **Se ve al compañero al despertar del ritual** (y en otras escenas con su propia animación), igual que en su pantalla.
- **La barra del jefe del Tragacampanas** sale con su nombre en las dos partes del cuerpo.

## 0.33.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: los Bailarines del Trébol** podían quedarse sin sus cargas en el PC que lleva la pelea.
- **Arreglado: las campanas de la Bestia Campana** tenían otro aspecto en cada pantalla.

## 0.32.0 (no salió sola, va incluida en la 0.61.0)

- **Las charlas dicen con quién se habla.** El subtítulo que ven los compañeros ponía solo «Charla de Hornet»; ahora dice
  también el personaje, en el idioma de cada uno: «Viuda (con Hornet)» y «Hornet (con Viuda)».
- **Arreglado: la Viuda en el PC del compañero.** Las campanas que lanzan bolas salían en otro sitio en cada pantalla y
  las bolas rebotaban distinto; ahora salen en el mismo sitio y van igual en todas. Las campanas del suelo no salían en el
  PC que no maneja a la jefa; ahora salen en todos, las pise quien las pise.
- **Arreglado: el letrero de «Hablar» de la Viuda seguía en plena pelea** en el PC de quien no habló con ella; hablarle
  otra vez abría la charla con la jefa atacando.
- **Arreglado: ataques que salían distinto en cada pantalla** en más jefes: campanas de la Bestia Campana y del
  ciempiés, rocas del Rey Calavera y del Cuarto Coro, rayos de Voltvyrm, lanzas y cadáveres del Conductor, pinchos del
  Trampero, hoces y cargas de los Bailarines del Trébol y la lava de los Capataces. Ahora los decide el PC que maneja al
  jefe y salen igual en todos.
- **Arreglado: Voltvyrm se quedaba quieto en su presentación** si los jugadores no estaban juntos al empezar.
- **Arreglado: el compañero desaparecía en algunas escenas**, como al jugar a los dados con Lumble: ahora se le ve
  arrodillado jugando, igual que en su pantalla.
- El anfitrión ve un aviso cuando alguien intenta unirse con otra versión del mod.

## 0.31.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: «Esperando a X para la pelea» en la galería de pines.** La bicho de la galería se tomaba por un jefe y su
  saludo esperaba a todos. Ahora las NPC no cuentan como jefes.
- La batalla del Gran Foro empieza a la vez en las dos, Garmond entra en las dos y su daño
  cuenta una sola vez; en la galería de pines cada uno juega su propia ronda a la vez (competencia), sin arrastrar al
  otro.
## 0.30.0 (no salió sola, va incluida en la 0.61.0)

- **El carro de huesos (ascensor manual) compartido:** cuando alguien lo mueve, se mueve igual en las pantallas de
  todos y lleva a quien va encima; quien entra en la sala lo encuentra donde está.
- **El ascensor de la Bodega, juntos:** espera a que estén todos dentro, y los golpes a su palanca valen para todos.
  Antes quien entraba primero bajaba solo y el compañero se quedaba arriba.
- **La alerta de los autómatas reparadores (Cog_07) es la misma para todos:** si uno los alerta, la reparación falla
  para todos, como en una partida de un jugador.
## 0.29.0 (no salió sola, va incluida en la 0.61.0)

- **Steam (opcional):** si juegas con Steam, el host abre una sala y tus amigos lo ven en Multijugador › Unirse ›
  **Amigos de Steam** (o entran desde Steam); en la pausa, **Invitar por Steam**. En la página Hostear eliges quién
  puede entrar por Steam: amigos, solo invitados o nadie. Sin Steam (o con GOG) todo sigue por dirección y código.
- **Partidas recientes:** en Unirse, vuelve de un clic a las últimas partidas en las que entraste por dirección.
- **Ponerse al nivel del host, sentado en un banco:** en Pausa › Multijugador › Compañeros, un invitado puede igualar
  su personaje al del host (máscaras, seda, aguja, habilidades, blasones y herramientas); antes ve un resumen y confirma.
  **Deshacer** lo deja como estaba. El host puede no permitirlo. Sustituye a la opción «Personaje nuevo: al nivel del
  host» de la página para unirse: un personaje nuevo empieza desde cero.
- **Tono de Hornet:** normal, más claro, mucho más claro, más oscuro o mucho más oscuro, y los demás lo ven igual.
- **Buscar actualizaciones** al abrir el juego (se puede apagar), **Abrir carpeta de los mundos**, **Pegar dirección
  y código** (para unirse con lo que te mandó el host) y **Mostrar mi IP** para el host.
- **La barra del jefe lleva el nombre que muestra el juego**, en tu idioma («Lace Perdida»).
- **Ajustes de la partida nuevos** (los decide el anfitrión, en seis grupos):
  - *Vida y dificultad:* **Daño recibido** (0,5× a 2×) y **Más vida solo con compañero en la sala**.
  - *Caer y revivir:* **Seda para revivir** (3, 6 o 9) y **Tiempo para revivir** (como el bind, 2, 3 o 5 s).
  - *Pantalla* (grupo nuevo): nombres, vida del compañero, flechas hacia el compañero, avisos, **barra del jefe** y
    **barras de los enemigos** (nuevas, con el estilo del juego).
  - *Mapa:* **Mapa compartido** (lo que explora uno sale en el mapa de todos, o cada uno el suyo).
  - *Viajes* (grupo nuevo): ir con un compañero, **Viajar juntos** (campana y tubos) y reaparecer con el host.
- **Siempre activos:** aturdir a los enemigos como en solitario y las escenas y jefes que esperan a todos ya no se
  pueden apagar.
## 0.28.0 (no salió sola, va incluida en la 0.61.0)

- **Arreglado: Esc en el panel Multijugador de la pausa cerraba todo** y volvía al juego. Ahora vuelve atrás una
  página, como «Volver», y desde la principal regresa a la pausa.
- **Ascensores compartidos:** cuando alguien usa un ascensor, se mueve igual en las pantallas de todos los que están en
  la sala y lleva a quien esté dentro. Antes cada uno veía el suyo: quien bajaba lo hacía solo en su pantalla y el
  compañero lo veía flotar en el hueco. Quien entra en la sala lo encuentra en la parada en que está.
- **El diario del cazador y los deseos de cazar cuentan para todos:** la muerte de un enemigo suma en el diario de cada
  jugador de la sala, la dé quien la dé. Antes solo contaba si el último golpe era tuyo y el enemigo lo movía tu PC.
## 0.27.0 (no salió sola, va incluida en la 0.61.0)

- **Entrar tarde a la pelea con Lace perdida:** quien vuelve a la sala (al morir, o porque llegó después) mientras los
  demás ya pelean no ve otra vez la intro de Lace: cae por la puerta, recupera el HUD y el mando, y se une a la pelea en
  marcha. Antes, en una pantalla salía la intro mientras el otro ya peleaba, y esa intro le quitaba el jefe a quien lo
  estaba moviendo.
- **Arreglado: las burbujas de Lace perdida dejaban invisible a un jugador** y sin poder moverse. Cuando el ataque de
  las burbujas atrapaba a un jugador cuya Lace movía otro PC, nadie lo soltaba. Ahora sale de la burbuja como en una
  partida de un jugador.
- **Arreglado: los golpes de Lace a un jugador arrastraban y herían al otro.** Si Lace atrapaba con sus tajos a un
  jugador, en el PC del otro se lanzaba contra él, lo arrastraba y lo dejaba sin mando aunque no lo hubiera tocado (a
  veces hasta caer).
- **Arreglado: un jefe se quedaba quieto si salía de la sala quien lo movía** (al morir o al irse en mitad de la
  pelea). Ahora sigue peleando con los que quedan.
- **Arreglado: el látigo en diagonal de Lace no salía en la pantalla del otro jugador,** y faltaban efectos de sus
  ataques (el aviso, las luces). Ahora los jefes con muchas piezas mandan primero las que su propio ataque enciende.
- **Los jefes atacan por turnos:** con dos o más jugadores cerca, el jefe cambia de objetivo cada 12 segundos, en un
  momento en que no está atacando. Antes, si iban juntos, podía atacar siempre al mismo.
- **Personaje nuevo al nivel del anfitrión:** en la página para unirse hay una opción nueva, «Personaje nuevo: al nivel
  del host» (por defecto) o «desde cero». Con la primera, quien entra por primera vez a un mundo empieza con las
  máscaras, la seda, la aguja, las habilidades, los blasones y las herramientas del anfitrión, en vez de empezar como
  al principio del juego. Solo cuenta la primera vez en ese mundo; tus partidas no se tocan.
- **No se guarda a mitad de una pelea:** el guardado automático de los invitados espera a que acabe la pelea con un
  jefe o una arena, como hace el juego.
- **Arreglado: «en un banco» en el panel** cuando ese jugador ya se había levantado y estaba peleando.

## 0.26.0 (no salió sola, va incluida en la 0.61.0)

- **El ritual de los corazones, juntos:** quien se sienta en el banco de los chamanes espera sentado a que lleguen los
  demás («Esperando a X para la escena»). Cuando están todos, el ritual empieza a la vez en todas las pantallas, todos
  ven el vídeo y entran juntos en la Memoria Roja. Al salir, cada uno despierta en el banco con su escena.
- **La maldición de la bruja, del grupo:** antes, cuando un jugador aceptaba la maldición, la bruja desaparecía para los
  demás y nadie más podía conseguir el blasón de la Bruja. Ahora los que están en la sala con la bruja van también,
  cada uno a su propia escena de la maldición; los que están en otra sala ven el aviso. Cuando el doctor de Belltown
  cura a uno, los demás malditos se curan también y quien no lo estaba recibe el blasón de la Bruja. Quien se une a un
  mundo donde la cura ya pasó lo recibe al cargar.
- **El daño de los golpes rápidos seguidos, igual en todas las pantallas:** el juego reduce los golpes rápidos al mismo
  enemigo (los alfileres que llegan juntos, las bombas, la tormenta de seda). Al pegarle a un enemigo que mueve otro PC,
  esa reducción se aplicaba dos veces: el segundo alfiler del Tri Pin hacía 5 de daño en tu pantalla y 2 de verdad.
  Ahora quita lo mismo que en una partida de un jugador.
- **Arreglado: el tipo especial de algunos golpes se perdía por la red** (la tormenta de seda llegaba sin su marca).
- **Las partes de jefe que pasan su daño al cuerpo** cuentan el daño entero también cuando el jefe lo mueve otro PC, y
  un golpe que tu pantalla da por parado lo decide el PC que mueve al enemigo con su daño completo.
- En los dos sentidos: aguja, tormenta de seda, Tri Pin, Tack y el veneno de la
  bolsa de veneno quitan lo mismo en las dos pantallas y una sola vez.

## 0.25.0 (no salió sola, va incluida en la 0.61.0)

- **Escenas juntos:** las escenas de historia que empiezan al entrar en una zona de la sala (Hornet herida que se
  desmaya, el encuentro con los chamanes, el Doctor, la inmersión del Abismo, el reto de la Cuna…) ya no empiezan si
  falta alguien, la dispare el anfitrión o un invitado. No basta con estar en la sala: todos tienen que llegar a la
  zona de la escena. Abajo a la derecha sale «Esperando a X para la escena» y quien falta ve «X te espera para una
  escena»; los avisos se quedan hasta que llegan todos o hasta que quien espera se aleja de la zona. Cuando están todos,
  la escena empieza a la vez en todas las pantallas. El anfitrión lo puede apagar en Ajustes › Partida («Escenas y
  jefes: esperar a todos»).
- **Los jefes y las arenas también esperan a todos:** la pelea no empieza (ni el jefe despierta ni se cierran las
  rejas) hasta que todos están dentro de la arena, no solo en la sala. Los avisos dicen «para la pelea». Vale para los
  jefes que despiertan al acercarse, con la aguja que canta o al cerrar las rejas, y para las arenas con oleadas.
- **Llegar a una pelea ya empezada:** quien llega con la pelea en marcha ve las rejas abiertas y la cámara lo sigue
  hasta que entra; al cruzarlas se cierran detrás de él, la cámara pasa a la de la arena y se une a la pelea. Puede
  entrar a ayudar, pero ya dentro no puede salir, como los demás.
- **Arreglado: el paquete del mensajero de un compañero se rompía solo.** Quien no había recogido el paquete de un
  encargo compartido llevaba uno «vacío»: el primer golpe que recibía lo rompía y cancelaba el encargo de todos (y al
  que sí lo llevaba se le iba como entregado). Ahora solo lleva paquete quien lo recogió.
- **Las charlas de los compañeros en subtítulo:** cuando un compañero habla con un personaje, los demás de la sala leen
  lo mismo abajo en la pantalla, en su idioma, sin dejar de jugar (como en el coop de Hollow Knight). Nadie se pierde
  la historia por no ser quien habla.
- **El prólogo también para quien se une:** quien entra por primera vez en un mundo ve la introducción del juego (se
  puede saltar como siempre) y luego aparece donde está el anfitrión.
- **El despertar del acto 3 para todos:** quien se une mientras el anfitrión está en el despertar del acto 3 entra y lo
  ve también, en vez de esperar a que acabe. Y quien llega al acto 3 sin haberlo vivido (se unió después) ve su propio
  despertar al entrar en el mundo.
- **Memorias juntos:** tocar un corazón de seda o abrir una memoria del hilo con la aguja también espera a que todos
  estén al lado, y después entran todos a la vez en la misma memoria. El orbe que la cierra también espera: quien lo
  toca primero aguarda en la plataforma de abajo, y al llegar los demás lo recogen todos juntos y vuelven a la vez.
- **Ningún jefe empieza en el PC de quien no ha llegado:** mientras uno esperaba a los demás para una pelea, el aviso
  de la pelea se mandaba igual y la empezaba en los otros PC aunque estuvieran lejos (pasaba con la Reina Flor de la
  memoria de Shellwood). Y si quien llegaba la empezaba en su PC, el que esperaba se quedaba fuera: ahora empieza en los
  dos.
- **Los corazones los recoge uno y los tienen todos:** los corazones de Flor, Coral, Cazador y Trébol (y los demás
  objetos únicos del mundo) eran de cada personaje: el que el anfitrión ya tenía seguía en el suelo para el invitado.
  Ahora son del mundo: si ya se recogió no sale para nadie, y al recogerlo uno desaparece del suelo de los demás y
  todos lo tienen, así cualquiera puede hacer el ritual. A quien está en la misma sala también le sale la pantalla del
  corazón; a quien está en otra, el aviso de objeto conseguido. Quien se une después recibe los corazones que ya tiene el
  mundo (mientras el ritual no se haya hecho).

## 0.24.0 (no salió sola, va incluida en la 0.61.0)

- **Volver al color original de la capa:** en Pausa › Multijugador › Tu Hornet, un botón deja la capa en su rojo de
  siempre sin dar la vuelta a todos los colores. El rojo se llama ahora «Original (rojo)».
- **Letrero del duelo más arriba:** sube cerca del borde de arriba de la pantalla para no tapar el centro de la pelea.

## 0.23.0 (no salió sola, va incluida en la 0.61.0)

- **Más escenario igual en todas las pantallas:** la hierba eléctrica chisporrotea también cuando pasa la Hornet de un
  compañero, los nenúfares y los escombros sueltos se apartan a su paso y las plataformas polvorientas sueltan su polvo
  cuando un compañero salta contra ellas. El tamaño de la hierba eléctrica, el giro de los escombros, la fuerza con la
  que salen despedidos y si caen rocas del polvo salen igual en todos los PC, en vez de sortearse en cada uno.
- **Letrero del duelo:** mientras dura un duelo amistoso, arriba en el centro queda un letrero con el rival y cómo
  terminarlo, hasta que acaba (como en el coop de Hollow Knight). También mientras hay un reto sin contestar, con los
  segundos que le quedan.

## 0.22.0 (no salió sola, va incluida en la 0.61.0)

- **El mismo escenario para todos (por contacto):** lo que un jugador dispara solo con tocarlo ahora también pasa en
  todas las pantallas: plataformas de hueso que se desmoronan al pisarlas, plataformas de musgo y de lava que se hunden,
  suelos que se derrumban, rocas y estalactitas que caen y paredes de ramas que explotan. También las placas de presión
  (las que vuelven a subir, las que se quedan hundidas y abren puertas, y las de trampa con cuchillas), trampillas y
  tapas, puentes de trampa (los que giran lo hacen hacia el mismo lado), plataformas colgantes que caen al aterrizar
  encima, plataformas de coral que se rompen tras varios golpes y lo que se dispara al tocarlo (como los chorros de lava
  del Abismo).
- **El musgo y las plataformas bajo los compañeros:** el musgo del suelo también se hunde bajo la Hornet de un
  compañero, no solo bajo la tuya, y las plataformas que se inclinan o se hunden al pisarlas hacen lo mismo bajo un
  compañero (con el mismo ángulo en todas las pantallas).

## 0.21.0 (no salió sola, va incluida en la 0.61.0)

- **Skins sin tirones y con menos memoria:** las imágenes de una skin se preparan aparte, sin frenar el juego: cargar
  cada hoja pasa de unos 80 ms (hasta 200, un tirón por hoja) a unos 2 ms. Se guardan comprimidas como las del propio
  juego: una skin completa ocupa unos 100 MB de memoria de vídeo en vez de 400, y ya no deja otra copia en la RAM.

## 0.20.0 (no salió sola, va incluida en la 0.61.0)

- **Skins completas:** una skin con todas sus hojas (el cuerpo de Hornet y las armas de los blasones, como MaidHornet,
  unos 60 MB) ya no se rechazaba entera por pesar demasiado: el máximo pasa de 60 a 120 MB por skin. Con la skin
  completa, el tajo de cada blasón también lleva la skin.
- **Menos espacio en disco:** de cada compañero se guardan como mucho sus dos últimas skins. Si vuelve a una de ellas no
  se envía otra vez; si se pone una tercera, la más vieja se borra.
- Protocolo 17: hace falta que todos tengan la 0.20.0.

## 0.19.0 (no salió sola, va incluida en la 0.61.0)

- **Menú Multijugador de la pausa centrado:** títulos, código y filas de botones van centrados, y las listas (jugadores,
  compañeros, Tu Hornet, grupos y ajustes de la partida, pasos de «Reportar un problema») van en una columna centrada con
  sus elementos alineados a la izquierda. El código va en su línea y sus botones debajo.
- **Las skins ya no parpadean:** al cambiar de sala o al hacer una acción (como un tajo), Hornet y los compañeros ya no
  se ven un instante con el aspecto normal: lo que aparece en ese momento lleva la skin desde el primer frame. Ojo: lo que
  la skin no trae (por ejemplo, el arma de un blasón) se sigue viendo normal.

## 0.18.0 (no salió sola, va incluida en la 0.61.0)

- **El escenario se rompe igual en todas las pantallas:** lo que un compañero corta, rompe o golpea en tu sala lo ves
  pasar en la tuya, con el mismo efecto: hierba, postes, cadenas y trapos colgantes, plantas de seda, enredaderas y
  plataformas colgantes, carteles y lámparas que se balancean, rompibles de varios golpes, bolsas y cristales
  flotantes, las grietas de paredes y suelos antes de romperse, y las campanas colgantes de los santuarios (cada golpe y la
  campana que cae cuentan para todos). La seda de una planta o de una campana es solo para quien la golpea.
- **Los temblores del mundo a la vez:** cuando la tierra tiembla (en el acto 3 y en algunas salas), tiembla a la vez en
  todas las pantallas de la sala, con el mismo sonido y la misma duración. Antes cada uno temblaba a destiempo.
- Protocolo 16: hace falta que todos tengan la 0.18.0.

## 0.17.0 (no salió sola, va incluida en la 0.61.0)

- **Aturdir con compañeros:** con más jugadores pegándole, un enemigo o un jefe ya no se aturde mucho antes que en
  solitario. Ajuste nuevo del anfitrión, «Aturdir a los enemigos», en «Vida y dificultad»: «Como en solitario» (por
  defecto: aguanta lo mismo que su vida extra), «Por jugadores» (cuantos más, más golpes hacen falta) o «Como el juego».
- **Levantar a un caído con cualquier blasón:** junto a un compañero caído, el bind es siempre el normal y lo levanta,
  como el foco en Hollow Knight. Ya no sale el ataque del blasón (el latigazo de la Bruja, la rabia del Guerrero, el
  modo del Segador…). Con el blasón Maldito ese bind cuesta lo que cabe en tu carrete.
- Protocolo 15: hace falta que todos tengan la 0.17.0.

## 0.16.0 (no salió sola, va incluida en la 0.61.0)

- **El botín cae igual para todos:** lo que sueltan enemigos y jefes, vasijas y otros rompibles, rocas de rosarios, hilos
  de rosarios y cofres sale en el mismo sitio y en la misma cantidad en todas las pantallas. Cada uno recoge lo suyo: lo
  que tú recoges no se lo quita a nadie.
- **Lo que rompe un compañero se ve en el momento:** si rompe algo, golpea una roca o un hilo de rosarios o abre un cofre
  en tu sala, lo ves pasar en tu pantalla, con su botín.
- **Menú «Multijugador» más ordenado:** todo alineado a la izquierda, con más aire entre filas y el mismo tamaño de letra
  en botones y títulos. Los ajustes de la partida van por grupos, con la vida y la dificultad primero.
- **Caído y cambio de sala:** quien está caído y cambia de sala ya no se queda atascado al entrar; llega tendido y sigue
  esperando a que lo levanten.
- Protocolo 14: hace falta que todos tengan la 0.16.0.

## 0.15.0 (no salió sola, va incluida en la 0.61.0)

- **Skins de Hornet que ven todos**, en el formato de hojas de Patchwork: una carpeta en
  `BepInEx/plugins/SilksongCoop/Skins/<nombre>` con las hojas de cada colección (`Knight/atlas0.png`…), o el Patchwork ya
  instalado. Los demás la reciben del mod una vez y la guardan en su caché; «Skins de los demás: No» las oculta solo para
  ti. El color de la capa también tiñe la skin. Guía en el README.
- **Página «Tu Hornet»** en «Multijugador»: color de la capa, skin, skins de los demás, abrir la carpeta de skins,
  volumen de revivir y mensajes rápidos, cada uno en su fila. «Compañeros» queda solo con lo de los compañeros, con más
  aire entre botones y la ayuda (desatascar, recargar la sala) aparte.
- **Volumen de revivir:** revivir suena con el atar del juego; de 100 % a 400 % se refuerza ese sonido para quien
  revive y para el caído.
- Protocolo 13: hace falta que todos tengan la 0.15.0.

## 0.14.0 (no salió sola, va incluida en la 0.61.0)

- **Resumen de la partida:** al volver al menú sale cuánto se jugó, los jefes vencidos, los rosarios conseguidos y las
  veces que caíste o moriste. Queda también en el registro.
- **Chat de texto:** Enter abre un campo abajo a la izquierda; Enter envía y Esc cancela. Los mensajes salen con el nombre
  en el color de cada jugador y se desvanecen al rato; con el campo abierto se ven los últimos. Mientras escribes, Hornet
  no se mueve ni se abre la pausa. Si tienes Enter puesto a una acción del juego, Enter sigue siendo esa acción.
- **Marcas del mapa compartidas:** las marcas que cada uno pone en su mapa salen también en el de los demás, en el mapa
  rápido y en el del inventario. Son solo para ver: no gastan marcas ni se guardan en tu partida. El anfitrión puede
  apagarlo en los ajustes («Ver las marcas de los compañeros»).
- **Duelo amistoso:** reta a un compañero de tu sala desde Pausa › Multijugador › Compañeros; si acepta, sus golpes y
  los tuyos se hacen daño como los de un enemigo, una máscara cada uno. Nadie cae ni muere por el duelo: pierde quien se
  quedaría a cero, y al acabar cada uno recupera la vida que le quitó. Termina también si se separan, si uno se va o si
  cualquiera lo termina desde el mismo botón.
- **Escoltar entregas:** cuando un compañero lleva un paquete frágil del mensajero, sobre él sale cuánto aguanta
  («Paquete 3/5», en rojo con el último golpe) y a todos les llega un aviso al recogerlo, si se rompe y al entregarlo.
  El paquete sigue siendo de quien lo lleva: solo sus golpes lo rompen.
- Protocolo 12: hace falta que todos tengan la 0.14.0.

## 0.13.0 (no salió sola, va incluida en la 0.61.0)

- **Una sola lava en el desafío de lava:** la lava que sube es la misma para todos y persigue al jugador en pie más
  bajo. Si cae cualquiera, la lava se para y baja como cuando juegas solo, para todos. Antes cada uno tenía su propia lava,
  que solo lo perseguía a él. Si alguien queda caído, su cuerpo sube junto al compañero en pie más bajo antes de que lo
  cubra la lava, para que lo puedan levantar.
- **Las carreras contra el corredor se ven en la sala:** cuando alguien reta al corredor, los demás que están en la
  cueva lo ven correr junto a su compañero. Antes se quedaba quieto en su sitio mientras la Hornet del otro corría sola.
- **Juegos de las pulgas como competencia:** si varios juegan a la vez el mismo juego de las pulgas, cada uno juega su
  ronda y arriba en la pantalla se ven los puntos de todos en vivo. Al acabar la última ronda sale quién ganó. El récord
  y el premio siguen siendo de cada uno.
- **Desafíos superados, a la vista de todos:** cuando un compañero supera la carrera de los tejedores, el desafío de
  lava, una carrera contra el corredor o el desafío final de la galería de pines, a los demás les sale un aviso.
- **El mismo laberinto para todos:** las puertas del laberinto llevan al mismo sitio en todos los PC, así que
  quienes cruzan juntos una puerta llegan juntos a la misma sala. Antes cada uno sacaba su propio laberinto y se separaban
  en la primera puerta. Si alguien se separa del grupo, sigue su propio camino.
- **Needolin a dúo:** los enemigos, personajes y mecanismos de la sala reaccionan también al Needolin de un compañero
  que toca cerca de ellos, no solo al tuyo: un enemigo se pone a cantar aunque lo toque otro, y oyes lo que piensa.
- **Dados y juegos de las pulgas de cada uno:** cada jugador tiene su propia banca contra el peregrino de los dados (y
  puede vencerlo aunque otro ya lo hiciera) y sus propios récords en los juegos de las pulgas, que deciden su premio. Antes
  la banca era una sola para todos y el récord del invitado no se guardaba. Los que están en la sala ven cada ronda que
  gana o pierde un compañero, y cuándo deja al peregrino sin banca.

- Protocolo 11: hace falta que todos tengan la 0.13.0.

## 0.12.0 (no salió sola, va incluida en la 0.61.0)

- **El mundo se comparte en vivo:** lo que hace cualquiera cambia el mundo de todos al momento, aunque esté solo en otra
  sala: personajes con los que se habló, jefes vencidos, misiones y rumores, salas visitadas y dibujadas en el mapa, y
  los objetos de cada sala (palancas, paredes, puertas, rocas). Antes, lo que hacía un invitado lejos del anfitrión no
  quedaba en el mundo guardado. Un objeto ya abierto nunca vuelve a cerrarse por quien tenía la sala cargada de antes.
- **La sala de cada uno lo ve al momento:** si un compañero cambia algo en el mundo (un personaje que se va, algo que
  aparece, una misión aceptada), en la sala donde estás también cambia sin volver a entrar. Si estás hablando o en una
  escena, espera a que termine. Un personaje con el que el compañero habla delante de ti no desaparece a mitad.
- **Puertas con llave para todos:** cuando alguien abre una cerradura, los que están en esa sala la ven abrirse. La
  llave se gasta para todos: si no tienes, la próxima que consigas ya estará gastada. Las palancas, paredes y puertas
  de una sala llegan a los demás al momento, no al salir de ella.
- **Hablar a la vez con el mismo personaje:** si dos jugadores hablan con él al mismo tiempo, los dos tienen la misma
  conversación y su amistad o su misión avanza un paso, no dos.
- **Viajar juntos:** cuando alguien viaja en campana o en tubo, a los que están en su sala les sale un aviso y, en la
  pausa (Compañeros), «Viajar también» durante un minuto y medio: si lo pulsan, llegan al mismo destino. Nadie viaja
  sin aceptarlo. Los que están en otra sala solo ven adónde fue.
- **Contadores del mundo que suman lo de todos:** las bayas vendidas, las bebidas compradas, la amistad de un personaje
  o lo comprado al mensajero cuentan lo que hizo cada uno, aunque lo hagan a la vez.
- **Los finales se ven juntos:** cuando alguien llega a un final, los que estaban en su sala lo ven a la vez; los de otra
  sala reciben un aviso y pueden ir a verlo desde la pausa (Compañeros → «Ver el final»). Saltar el final, los créditos
  o los resultados es por votación: se salta cuando todos los que lo ven lo pulsan. Si es el final del anfitrión, la
  partida se cierra cuando los demás acaban el suyo, con cada personaje guardado. Los finales vistos se suman: el mundo
  recuerda los de todos.
- **Arreglado:** si el anfitrión cerraba la partida justo cuando un invitado salía al menú, el personaje del invitado
  podía guardarse vacío (como una partida nueva).
- **Acto 3 en coop:** lo empieza el anfitrión al cargar el mundo. Quien se une mientras despierta espera a que acabe y
  entra con el mundo ya en el acto 3, sin ver la escena por su cuenta. Si el mundo pasa al acto 3 en plena partida
  (otro jugador llegó a ese final), todos reciben un aviso: empieza cuando el anfitrión vuelve a cargar el mundo.
- Protocolo 10: hace falta que todos tengan la 0.12.0.

## 0.11.0 (no salió sola, va incluida en la 0.61.0)

- **Compañeros en el mapa:** con el mapa abierto (el rápido o el del inventario, ampliado en la zona), cada compañero sale
  como una brújula de su color con su nombre debajo, en la sala y el sitio en que está, y en rojo si está caído. Como la
  brújula propia, hace falta llevarla puesta: el que la lleva sale en el mapa de los demás y ve a los que también la
  llevan. Solo en salas que ya tienes dibujadas. El anfitrión puede quitar lo de la brújula («Compañeros en el mapa sin
  brújula») o apagarlo («Ver a los compañeros en el mapa»).
- **Cambios de quién mueve a un enemigo más seguros:** cada cambio lleva un número, y un aviso de un cambio anterior que
  llega tarde ya no puede dejar al enemigo en un estado viejo cuando cambia de manos varias veces seguidas.
- **Detector de desincronía:** cada pocos segundos, el anfitrión compara con cada invitado de su sala lo que debe ser
  igual en todos (qué enemigos siguen vivos y quién mueve cada uno). Si algo difiere dos veces seguidas, el registro dice
  exactamente qué. Solo diagnóstico: no cambia nada del juego, pero ayuda mucho a arreglar un fallo reportado.
- **El registro dice si falta algún enlace con el juego:** al arrancar cuenta los métodos del juego que usa el mod y
  avisa con su nombre si alguno no está (por ejemplo, tras una actualización del juego).
- **Mensajes rápidos:** con las teclas 1 a 4, o en el mando pulsando un stick hacia dentro (L3 o R3) e inclinando el
  derecho, se avisa a los compañeros: «¡Aquí!» marca tu sitio, «¡A por él!» marca el enemigo más cercano (la marca lo
  sigue), y «¡Ayuda!» y «¡Espera!» son solo el aviso. Todos ven el aviso con tu nombre, y los de tu sala, la marca de tu
  color durante unos segundos. Una tecla o un botón que asignaste a una acción del juego no envía nada. Se apagan en
  Multijugador → Compañeros → «Mensajes rápidos».
- **Color de la capa:** en Multijugador › Compañeros cada uno elige el color de la capa de su Hornet (rojo, naranja,
  amarillo, verde, turquesa, azul, morado o rosa) y los demás la ven así, también quien entra después. Ayuda a
  distinguir a cada una. Solo cambia la capa: la máscara y el cuerpo quedan igual.
- Protocolo 9: hace falta que todos tengan la 0.11.0.

## 0.10.0 (no salió sola, va incluida en la 0.61.0)

- **Quien entra tarde en una pelea de jefe o en una arena se pone al día:** al llegar a la sala, el control de la pelea
  se pone donde va en los demás (bloqueo de cámara, puertas y final del jefe incluidos) y suena la música del jefe; una
  arena ya empezada arranca también para él y avanza sola hasta la oleada en la que van los demás, sin los enemigos que ya
  murieron, y una ya terminada queda abierta. Antes, quien llegaba tarde veía la sala como si la pelea no hubiera
  empezado y, al acabar, su arena no terminaba nunca.
- **Los enemigos que invoca otro enemigo se ven y se golpean en todos los PC:** antes solo existían en el PC que movía
  al que los invocaba. Ahora se crean en todos, los mueve ese PC y sus golpes y su muerte se comparten como los de
  cualquier otro enemigo.
- **Vida extra con compañeros** (ajustes del anfitrión en el panel «Multijugador» de la pausa): «Vida de los jefes»
  (1,5× por defecto) y «Vida de los enemigos» (1× por defecto) son la vida con un compañero; cada compañero más suma lo
  mismo otra vez. No se les sube la vida (las fases de los jefes dependen de ella): se divide el daño que reciben en el
  PC que los mueve, guardando lo que sobra del redondeo para el golpe siguiente, así el total es justo el elegido. «Vida
  extra igual para toda la partida» (activado por defecto) cuenta a todos los de la partida, estén donde estén;
  desactivado, solo a los compañeros de la sala.
- **Los enemigos que se esconden «muertos» y vuelven** (las moscas del Gloom Beast y las del Maestro) se ven y se
  golpean igual en todos los PC: su caja de golpes y si el juego los da por muertos vienen del PC que los mueve. Antes
  los compañeros no podían golpear a las moscas del Maestro. Los enemigos que recicla otro van siempre con el PC que
  mueve a ese, y uno que vuelve a la vida tras morir de verdad vuelve en todos los PC.
- **El hilo negro (acto 3) es el mismo en todos los PC:** cada PC sorteaba por su cuenta si un enemigo tenía hilo
  negro, así que el mismo enemigo podía verse negro, con el doble de vida y ataques de hilo en uno y normal en otro.
  Ahora lo decide el PC que lo mueve, y en los demás se transforma con el mismo fundido cuando se transforma allí.
- Los enemigos conservan en todos los PC el **color y la profundidad** que les dan sus acciones: las moscas del Maestro
  vuelven negras desde el fondo y se funden a su color mientras bajan. Antes los compañeros las veían negras.
- Los enemigos que aparecen más tarde en la sala (los autómatas de la oleada de Cog_05) ya no se ven negros, como con
  hilo negro, en el PC que no los mueve.
- **Los enemigos que coloca y despierta una pieza de la sala** (las trampillas de los autómatas de Cog_05) salen igual
  aunque la active un compañero que no los mueve: el PC que los mueve hace con su propia pieza lo mismo, en el mismo
  sitio, y no lo repite cuando llega él. Antes, en ese PC nacían fuera de la vista y se volvían a dormir.
- **Los enemigos que una sala enciende según las habilidades del personaje** (los peregrinos de Bone_04 con el dash,
  los autómatas de Under_18 con el arpón) los ve igual quien tiene menos habilidades: manda lo que ve el PC que los
  mueve, que los enciende o los esconde en los demás. Antes, el invitado no los veía ni podía pegarles mientras el host
  peleaba con ellos, o el host los veía quietos.
- **Lo que una sala elige al azar entre grupos de enemigos** (la oleada de autómatas de Cog_05 tras su arena) sale
  igual en todos los PC: manda la elección del dueño de la sala. Antes, cada PC encendía otra oleada y el compañero veía
  enemigos quietos mientras los que se movían eran invisibles. También cuando elige varios seguidos y cuántos: los
  acólitos que salen al volver a la biblioteca (Library_01) son los mismos en todos y se mueven igual. Y cuando el grupo
  lo enciende un componente de la sala al cargar: los Conch Drillers de Coral_38 salen en el mismo sitio para todos.
- **Jefes, repaso en coop:**
  - Los jefes que empiezan cuando alguien entra en una zona (el Trobbio Atormentado) empiezan aunque entre un
    compañero y el jefe lo mueva otro PC. Antes, la pelea podía no empezar nunca.
  - Una marioneta de jefe ya no puede quedarse corriendo su propia IA en un PC que no la mueve (estados distintos y
    ataques de más): si algo la enciende, el mod la vuelve a apagar.
  - Aceptar el reto o despertar a un jefe que mueve otro PC (la Reina Cazadora, el Rey de Coral) arranca la pelea en
    todos. Antes, si quien aceptaba no era quien lo movía, la pelea no empezaba.
  - Los jefes que mueren con su propia secuencia (el corazón del Rey de Coral) la hacen en todos los PC, con su diálogo
    final y la salida de la memoria. Antes, el compañero se quedaba con la pantalla en blanco.
  - El título del jefe sale también en los compañeros cuando el nombre depende de la partida.
  - Los cambios de escenario de las fases del jefe (el fondo y las olas de Lace Perdida) se ven en todos los PC.
  - El daño que recibe tu Hornet ya no hace saltar los efectos de daño (sonido apagado, vida) en los compañeros.
  - Los jefes que el juego carga aparte de su sala (la Bestia Campana, el Cuarto Coro, el Gnat de Greymoor) se
    sincronizan como los demás. Antes, cada PC peleaba con el suyo en un sitio distinto.
  - Las partículas de los enemigos (polvo, chispas, humo) se encienden y apagan igual en todos los PC. Antes, el polvo
    del Último Juez no dejaba de salir en los compañeros.
  - El Cuarto Coro pelea y muere igual en todos los PC: su cuerpo, sus manos y sus golpes siguen al PC que lo mueve.
    Antes, en el compañero el cuerpo atacaba por su cuenta y seguía en pie después de morir.
  - Voltvyrm se ve en todos los PC: antes, en el compañero su núcleo era invisible toda la pelea y sus tentáculos
    no se movían.
  - El final del Fantasma (el choque de agujas) lo ven y lo juegan todos: cada uno hace la parada con su Hornet y el
    remate sale cuando la hicieron todos. Quien ya la hizo espera a los demás aunque su tiempo se acabe, con un aviso de
    a quién espera; a los demás les avisa que ya les toca. Si alguno no llega a tiempo, falla para todos y el jefe sigue
    peleando en todos los PC. Antes solo lo vivía el PC que movía al jefe y en los demás seguía peleando.
  - La aguja del Fantasma vuela, se clava y vuelve igual en todos los PC (los objetos sueltos que lanza un jefe van con
    el PC que lo mueve). Antes, en el compañero se quedaba clavada donde estuviera y a veces salía otra un instante.
  - El aviso de «Parada» solo le sale a cada uno en su pantalla, no repetido desde el PC que mueve al jefe.
  - Bailarines de Engranaje: el director del baile (que elige al azar patrones, posiciones y peligros) corre solo en el PC
    que mueve a los bailarines y los demás siguen sus pasos, con el mismo peligro elegido. Antes cada PC bailaba su
    propio patrón. Sus líneas de apuntado señalan en todos los PC hacia donde van a cargar (antes apuntaban a otro lado).
  - Los efectos que lanza un jefe y que se manejan solos (la onda extra del rugido de los Bailarines) se apagan en todos
    los PC cuando se apagan en el que los creó. Antes, en el compañero seguían saliendo sin fin.
  - Los golpes que da el PC que mueve a un enemigo (o un peligro de la sala) sacan sus efectos (engranajes, sangre,
    destello, sonido) también en los demás PC. Antes solo se veían los golpes a la marioneta.
  - Si un compañero mata a un enemigo que tiene agarrada a tu Hornet (Groal con ella en la boca) y el enemigo no la
    suelta, se suelta sola a los pocos segundos. Antes se quedaba invisible y sin control.
  - Con muchos enemigos a la vez (las moscas de la Madre de moscas), el PC que los mueve dejaba de mandar sus
    posiciones a los demás por un error de tamaño, y en los compañeros se quedaban quietos. Ahora se reparten en varios
    mensajes según lo que ocupan.
  - **Primera Pecadora:** cuando uno interactúa con su santuario, la escena sale para todos los de la sala: cada uno ve
    el diálogo y la visión del enlace a su ritmo (al que va detrás no se le corta), la sala pasa al recuerdo en todos y
    la jefa la mueve quien la despertó. Después cada uno habla con su espíritu y hace su recuerdo para la habilidad.
    Antes, si la jefa la movía otro PC, la Hornet que enlazaba se quedaba arrodillada para siempre; el compañero no veía
    el diálogo, su sala seguía con la estatua y luego su santuario empezaba otra pelea por su cuenta.
  - **Primera Pecadora, en pelea:** sus dagas salen en todas las pantallas, en el mismo sitio, y las agujas quedan
    clavadas donde caen en todas (antes, en los compañeros no salían y las agujas se quedaban quietas). Las explosiones
    de la segunda fase y sus círculos salen en el mismo sitio en todos (antes cada PC los ponía en otro lado). Y su
    carga con garras atrapa y acuchilla a cualquier Hornet que tenga delante, no solo a la del PC que la mueve: antes
    atravesaba a los demás.
  - **Hilandera:** al vencerla, todos los de la sala la enlazan con su Hornet, reciben la Agujolín y entran en su
    recuerdo. Antes solo podía el del PC que la movía: en los demás la jefa desaparecía sin final.
  - **Trobbio:** su caída final y su cuerpo quedan en el mismo sitio en todas las pantallas. Antes cada PC lo movía a
    su manera y acababa en otro lado. Lo mismo con la Hilandera vencida y los demás jefes que terminan por su cuenta.
  - Lo que un jefe deja marcado en la historia desde su propia pelea (como la Madre Musgosa vencida) queda marcado
    para todos los de la sala. Antes solo para el del PC que la movía.
  - Los eventos de una pelea con nombres largos (más de 32 letras) llegaban cortados a los compañeros y no hacían nada
    allí. Ahora llegan enteros.
  - Dentro de una memoria ya no se puede «Ir con un compañero» ni «Recargar la sala» (sí «Desatascar»): salir así se
    saltaba la memoria y dejaba su desenfoque puesto en todas las salas hasta reiniciar el juego.
  - Al unirse mientras el host está en una memoria, la pantalla de unirse dice que el mundo llega cuando salga. Antes
    se quedaba en «Recibiendo el mundo del host...» y parecía que no conectaba.
  - Los enemigos grandes, con muchas piezas, encienden y apagan en los compañeros todas las que cuentan (golpes, daño,
    lo que se ve). Antes, en un jefe con más de 64 piezas, las últimas no se encendían nunca.
  - **Los Desentrañados (el Conductor):** los husks que caen al morir y vuelven a salir siguen en todos los PC. Antes,
    en el compañero, morían de verdad y desaparecían, así que se quedaban sus cadáveres en el suelo y ya no volvían. Y un compañero sin la llave de esa pelea entraba en la sala sin el jefe: la llave ahora es de
    todo el mundo coop, como las puertas.
  - **Baba de las moscas de la Losa:** cuando la baba de una mosca mediana pilla a tu Hornet, tus compañeros la ven
    cubierta de baba y sacudiéndose (antes desaparecía), y si en el PC que mueve a la mosca la baba acaba sin pillar a
    nadie, la tuya ya no se apaga con tu Hornet dentro (se quedaba invisible y sin control para siempre).
  - **Padre de la Llama:** el jefe y sus cuatro brazos los lleva un solo PC y los demás pasan por sus mismos estados,
    con los mismos valores al azar; los golpes de cualquiera a los brazos y al núcleo cuentan. Sus llamas salen en todos
    los PC en el mismo sitio, con la misma forma y la misma explosión, y la Hornet de cada uno se quema con ellas. Antes
    cada PC llevaba su propia pelea: las llamas iban a por la Hornet de cada uno, los golpes de los compañeros no
    rompían nada y el rugido del principio podía dejar a un compañero sin control para siempre.
- **Equipo de la Losa:** cuando un capturado recupera su equipo en la Losa, los demás que siguen sin capa recuperan el
  suyo (blasón, herramientas y rosarios guardados), con un aviso. Quien sigue sin capa con la pelea de la capa ya
  terminada en el mundo lo recupera solo. Antes, un compañero que llegaba después de que otro terminara esa pelea se
  quedaba sin su equipo.
- **Registro depurado:** más limpio y fácil de compartir en un reporte.
- **Los avisos del mod salen abajo a la derecha**, donde no tapan el HUD del juego ni el del compañero.

## 0.9.0 (no salió sola, va incluida en la 0.61.0)

- **Los fallos se reportan en el servidor de Discord** ([discord.gg/xAa9xr9P8h](https://discord.gg/xAa9xr9P8h), en
  inglés): «Reportar un problema» explica los pasos y tiene un cartel de Discord, «Reportar en Discord», que abre el
  servidor y la carpeta con una copia limpia del `SilksongCoop.log`, lista para adjuntarla al formulario de
  `#bug-reports`; «Abrir carpeta del registro» vuelve a abrir esa carpeta. El mod ya no abre issues de GitHub ni copia el
  registro al portapapeles.
- Cartel **«Únete al Discord»**, con el logo de Discord, en la pantalla «Multijugador» del menú del título. Los dos
  carteles se eligen con el mando como cualquier otro botón.
- El mod no manda nada a Discord por su cuenta: solo abre el enlace y la carpeta.
- El estado de la conexión en la pantalla «Multijugador» («Sin partida», «Conectando con el host...», por qué terminó la
  partida) sale en el idioma del juego; antes salía siempre en español.

## 0.8.0 (no salió sola, va incluida en la 0.61.0)

- **Peleas de jefe para todos:** cuando un jugador entra en la arena de un jefe, la pelea empieza en las pantallas de
  todos los que están en la sala, y todos ven el título del jefe, oyen su música y sienten su rugido. Cuando el jefe
  muere, la pelea termina para todos: cada uno ve su cadáver y la sala se abre igual en todas las pantallas.
- Un jefe solo cambia de jugador cuando está en calma (en reposo o eligiendo su siguiente ataque), nunca a mitad de
  un ataque, y tarda algo más que un enemigo normal en cambiar.
- Cambia el protocolo de red (versión 7): la 0.8.0 no se conecta con versiones anteriores.

## 0.7.0 (no salió sola, va incluida en la 0.61.0)

- **Captura en grupo** (ajuste nuevo del host, activado por defecto): cuando la Mosca de Losa atrapa a un jugador, los
  que están en la misma sala van también a la Losa, cada uno a su jaula y con lo que el juego le hace al capturado
  (rosarios guardados aparte, el blasón sin capa y sin herramientas). Los compañeros caídos en esa sala se levantan
  antes con la vida completa para ir con el grupo, y quien está en un banco o en una escena va en cuanto termina. Los
  que están en otra sala no se mueven: a todos se les avisa «Se llevaron a X a la Losa».
- La captura en grupo sigue las mismas reglas que la mosca: no se lleva a quien aún no tiene el salto de pared (de la
  Losa no se sale sin él), ni a quien lleva el blasón maldito. En el acto 3 la mosca ya no aparece.
- Un enemigo que tiene agarrada a la Hornet de un compañero (un agarre, o la Mosca de Losa con ella en su jaula) sigue
  en el juego de ese compañero hasta soltarla, así que no puede acabar haciéndole la captura a otro. Si el compañero
  sale de la sala atrapado, el enemigo vuelve a como estaba al entrar.
- «Ir con un compañero» avisa de que no se puede mientras estás atrapada en una jaula.
- Cambia el protocolo de red (versión 6): la 0.7.0 no se conecta con versiones anteriores.

## 0.6.0 (no salió sola, va incluida en la 0.61.0)

- **Enemigos compartidos**: cada enemigo lo mueve el juego de un jugador, el que está más cerca, y los demás lo ven en el
  mismo sitio haciendo lo mismo. Antes cada jugador tenía su propia copia de cada enemigo, que se iba por su lado en
  cuanto empezaba la pelea (medido: 11,5 unidades de diferencia de media; ahora 0,05).
- Tus golpes a un enemigo que mueve un compañero cuentan: su vida baja para todos, y la seda y los efectos del golpe te
  llegan al momento. La vida de los enemigos es la misma para todos (antes el mismo enemigo podía tener distinta vida en
  cada pantalla).
- Cuando un enemigo muere, muere en todas las pantallas y **cada jugador recibe su propio botín**. Un enemigo que murió
  antes de que entraras en la sala sigue muerto para ti.
- Si un compañero se acerca más a un enemigo, o le pega, el enemigo pasa a su juego sin saltos: sigue con lo que estaba
  haciendo.
- Los sonidos de un enemigo (pasos, gritos, ataques) se oyen igual en todas las pantallas, aunque lo mueva otro.
- Lo que lanzan los enemigos (bombas, proyectiles, ondas) sale en todas las pantallas a la vez, y explota en el mismo
  momento y sitio para todos. Los destellos y efectos de sus ataques también se ven igual.
- El veneno, las descargas y las nubes que dañan que le pones a un enemigo que mueve un compañero también cuentan: cada
  tick le quita vida para todos.
- Cuando tu aguja choca con el ataque de un enemigo que mueve un compañero, el enemigo reacciona a la parada igual que
  si la hubiera hecho él. Un enemigo que se cubre bloquea tus golpes también en tu pantalla.
- **Arenas compartidas**: cuando una arena empieza para un jugador, empieza para todos los que están en la sala, y las
  oleadas avanzan a la vez con las muertes de cualquiera.
- Los jefes con una muerte especial (por fases) mueren de verdad en todas las pantallas.
- Cambia el protocolo de red (versión 5): la 0.6.0 no se conecta con versiones anteriores.

## 0.5.0 (no salió sola, va incluida en la 0.61.0)

- **Capullos compartidos**: ves el capullo de tus compañeros, con su aspecto (normal, con rosarios o maldito), y el
  tuyo lo ven ellos. Si rompes el de un compañero, él recupera sus rosarios y su seda aunque esté en otra sala, y se
  le avisa de quién fue. Quien lo rompe no se queda con nada. Cuando alguien recupera su capullo, en las demás
  pantallas también se rompe. El capullo de quien no está conectado no se ve.
- **Reaparecer con el host** (ajuste nuevo del host, activado por defecto): si caen todos, los invitados vuelven al
  banco del host en vez de cada uno al suyo, y ese banco queda como el suyo. Así el grupo no queda repartido por el
  mapa.
- **El pasto se mueve al paso de tus compañeros**, igual que con tu Hornet.
- **En las salas oscuras cada compañero lleva su propio círculo de luz**: antes, lejos de tu Hornet, se perdía en la
  oscuridad.
- **Aviso de conexión** arriba en el centro: ping alto, conexión inestable, «sin conexión: esperando» con los segundos,
  y «conexión recuperada» al volver. Así sabes por qué tu compañero se quedó quieto.
- Solo se juntan jugadores con la misma versión del mod **y del juego**; si no, se avisa de que el host usa otra.
- El host deja de atender a un jugador que manda una cantidad de mensajes imposible jugando, sin cortar la partida.
- Cada línea del registro (`SilksongCoop.log`) lleva la hora común de la partida (`s=`), la misma en todos los PC, para
  poder comparar los registros de un fallo.
- Cambia el protocolo de red (versión 4): la 0.5.0 no se conecta con versiones anteriores.

## 0.4.0 (no salió sola, va incluida en la 0.61.0)

- **Ves a tus compañeros en el HUD**, arriba a la derecha y con los sprites del juego: su nombre, sus máscaras, su
  seda y si está caída, en pausa, en un banco o en otra zona. Cuando le cambia la vida, sus máscaras salen un momento
  sobre su cabeza, y una flecha en el borde de la pantalla señala a los compañeros de la sala que no se ven.
- **El nombre sobre cada compañero** se escribe con la letra de los títulos del juego.
- **Caer y revivir**: si te quedas sin vida y queda un compañero en pie, no mueres: quedas tendida y él te levanta
  haciendo bind a tu lado. Su bind no le cura a él, te levanta a ti con la vida que diga el host, unos segundos
  invulnerable. Mientras espera, los enemigos no la ven ni la golpean. Se avisa a todos de quién cayó, sobre el cuerpo se ve qué hacer y el caído ve quién lo está levantando.
  Pasados unos segundos, la cámara del caído mira al compañero en pie de su sala, con la luz alrededor, y vuelve al
  cuerpo si este se va.
  Si caen todos, todos mueren de verdad, como siempre (capullo incluido). Sentarse en un banco levanta con la vida
  completa a los caídos de esa sala. Si la partida se cierra mientras estás caída, te levantas con 1 máscara.
- **Ajustes nuevos del host**: revivir a los caídos, vida al levantarse (1, 2, 3 o todas), segundos invulnerable y si el
  banco levanta a los caídos.
- Cambia el protocolo de red (versión 3): la 0.4.0 no se conecta con versiones anteriores.

## 0.3.0 (no salió sola, va incluida en la 0.61.0)

- **Ves todo lo que hace la Hornet de tu compañero, tal como se ve en su pantalla**: cada tajo, dash, salto y aterrizaje,
  los efectos de la aguja, luces, partículas y destellos, también lo que deja en el mundo (polvo, chispas en la pared,
  proyectiles y efectos de herramientas) y los efectos de blasones o herramientas que tú no tienes. En vez de rehacer cada
  animación una a una, el mod copia lo que se está dibujando, así que no falta ninguna, y las copias son solo visuales: no
  pueden golpear, chocar ni activar nada.
- **También los tintes y destellos**: los cambios de color del compañero (el veneno en las herramientas, los destellos,
  cualquier efecto que cambie el color de Hornet o de lo que crea) se ven igual en tu pantalla.
- **Lo que hace el mundo por tu compañero**: las salpicaduras y estelas cuando nada, el polvo de lo que pisa y cualquier
  otro efecto que crea el mundo cuando su Hornet lo toca se ven también en tu pantalla.
- **Las animaciones propias de cada blasón**: la Hornet del compañero usa los sprites exactos de su blasón (y los del
  viento o cualquier otro juego de sprites del juego), aunque tú no tengas ese blasón.
- **Bien desde la primera vez**: las copias de todas las partes de Hornet se preparan, unas pocas por frame, cuando tu
  compañero entra en la sala, y las de lo que lanza se reutilizan; así hasta el primer tajo, herramienta o habilidad de
  la sesión se ve completo y sin tirones.
- **Oyes a tu compañero**: sus tajos, saltos, dash, aterrizajes, pasos, voces, curaciones, habilidades, herramientas y
  burlas suenan en tu PC con el mismo sonido, volumen y tono, a la vez que lo ves hacerlo. Si está lejos se oye menos, y
  a más de media pantalla larga deja de oírse.
- **«Multijugador» en el menú de pausa**, entre Opciones y Salir al menú, con el mismo estilo que el juego:
  - **La partida:** el mundo, el código (oculto hasta que lo pides, y se puede copiar) y quién está conectado con su ping.
  - **Compañeros:** la vida, la seda, los rosarios y la zona de cada uno, y si está en pausa, en un banco o muerta.
  - **Dar rosarios** a un compañero (10, 50, 100, 200, 500 o todos). Lo comprueba el host: que los tengas y que al
    otro le quepan, así que nunca se pierden.
  - **Ir a su lado:** apareces junto a tu compañero, en su sala o en la tuya, sin caer encima de él ni en pinchos. Si
    ahora no se puede (estás en un banco, o alguno está en una escena o en una memoria), se dice por qué.
  - **Desatascar** (vuelves al último suelo seguro) y **Recargar la sala**.
  - **Expulsar** (solo el host, pulsando dos veces) y **Cerrar partida**: los invitados se desconectan y su personaje se
    guarda en tu mundo, y tú sigues jugando. Desde el mismo panel la **vuelves a abrir** sin salir al título.
  - **Salir de la partida** (invitado): tu personaje se guarda en el mundo del host y vuelves al título.
  - **Ajustes de la partida**, que decide el host y ven todos: si la pausa para el juego, si se pueden regalar
    rosarios y si se puede ir con un compañero.
- **La pausa no para el juego en coop** (como en cualquier multijugador): tu Hornet se queda quieta, pero el mundo y tus
  compañeros siguen. El host puede cambiarlo en los ajustes.
- **Si la partida se corta** (el host la cierra, te expulsa o se pierde la conexión), el invitado ve el motivo arriba
  de la pantalla y vuelve solo al título, en vez de quedarse jugando un mundo que no puede guardar.
- **Entrar con el host en pausa:** quien se une recibe el mundo aunque el host tenga la pausa abierta (por ejemplo,
  mientras copia el código).
- **Reportar un problema**, desde el título y desde la pausa: abre un *issue* en GitHub y deja a mano una copia del
  registro sin datos personales para adjuntarla.
- Avisos arriba de la pantalla (rosarios recibidos, expulsiones, partida cerrada), nombres de zona como los del juego,
  textos del menú más grandes y los nombres de los compañeros ocultos mientras está la pausa.
- **Red más ligera:** la copia de la Hornet del compañero solo manda lo que aparece, cambia o desaparece (con la lista
  completa unas veces por segundo, por si se pierde algo), repite menos lo que no cambia y ya no se mandan paquetes
  vacíos. Un jugador peleando pasa de unos 13 a menos de 10 KB/s, y uno quieto de unos 5 a 2-4 KB/s.
- El registro apunta cada minuto lo que gastó la red, para diagnosticar tirones o cortes con solo el archivo.
- Cambia el protocolo de red (versión 2): la 0.3.0 no se conecta con versiones anteriores.

## 0.2.0 (no salió sola, va incluida en la 0.61.0)

- **Mundos coop aparte**, como en HKMultiplayer: el multijugador nunca toca tus cuatro partidas normales. El host elige
  o crea un mundo (hasta 4): nuevo (clásico o modo Acero) o copia de una de sus partidas, que se queda como estaba. Al
  unirte recibes el mundo del host y entras solo; tu personaje (vida, seda, habilidades, blasones, herramientas,
  objetos, compras, mapas) es tuyo y se guarda en el mundo del host, así que al volver sigues donde lo dejaste. El mundo
  se guarda en los bancos, al salir y cada 2 minutos; el personaje de cada invitado, además, cada 30 segundos. Cada vez
  que se abre un mundo se hace una copia de seguridad (se guardan las 5 últimas).
- Banco compartido: sentados en el mismo banco, cada uno ocupa su sitio, lado a lado y en el mismo orden en todos los PCs
  (y sin meterse en la pared). Quien ya está sentado se desliza para dejar sitio en cuanto otro se acerca, y vuelve al
  centro si se queda solo; nadie salta de golpe.

## 0.1.0 (no salió sola, va incluida en la 0.61.0)

En desarrollo, todavía no se puede jugar.

- Plugin de BepInEx 5 con registro propio (`BepInEx\SilksongCoop.log`) y comprobación de la versión del juego: con una
  versión distinta de la 1.0.30000, el mod se apaga solo y el juego funciona normal.
- Núcleo de red cifrado (UDP, código de partida, X25519 + ChaCha20-Poly1305) con sus pruebas.
- Abrir una partida y unirse a ella por IP y código.
- Botón «Multijugador» en el título, con el aspecto de los menús del juego: tu nombre, hostear (puerto, con el código
  oculto hasta que lo muestres), unirse (dirección, puerto y código) y salir de la partida. Recuerda tu nombre, el puerto
  y la última dirección en `BepInEx\SilksongCoop.settings.json` (nunca el código).
- Los compañeros se ven en la misma sala: posición, dirección, sprite exacto de Hornet en cada momento, parpadeo de
  invulnerabilidad y su nombre encima. Al cambiar de sala dejan de verse y se vuelven a ver al juntarse.
