# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | **Español** | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** es una aplicación para Windows 11 que **cifra y sube archivos directamente a Google Drive sin consumir almacenamiento local** (**compatible con Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Arrastra y suelta o copia/mueve archivos en el **explorador integrado** —diseñado con el aspecto y las funciones del Explorador de archivos de Windows— para subirlos directamente sin ocupar espacio local, o usa el **Explorador de archivos de Windows** integrado cuando también quieras conservar archivos en tu PC viendo en tiempo real su estado en línea (solo en la nube ☁) / sin conexión (guardado en el PC ✓).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-es-dark.gif">
    <img src="../assets/gifs/hero-vault-es.gif" alt="Vista previa de CryptDrive: explorador integrado, carga directa cifrada mediante arrastrar y soltar, integración con el Explorador de archivos de Windows y bloqueo en 1 clic" width="880">
  </picture>
</p>

Tanto los nombres de archivo como su contenido se cifran localmente en tu PC con AES-256 antes de enviarse (el archivo de clave protegido por contraseña `masterkey.cryptomator`, así como las fechas de modificación, tamaños, cantidad de elementos y el nombre propio de la carpeta de la bóveda se almacenan sin cifrar en Google Drive).

- **Explorador integrado con el aspecto y las funciones del Explorador de archivos de Windows, sin curva de aprendizaje**: Usa pestañas, barra de direcciones, Panel de navegación, 7 modos de vista, selección por marco, cambio de nombre con `F2`, búsqueda rápida `Ctrl+F` (índice de búsqueda local cifrado) y temas Claro/Oscuro exactamente con la misma naturalidad que el Explorador de archivos de Windows.
- **Arrastra y suelta o copia/mueve en el explorador integrado para cifrar y subir directamente a Google Drive sin consumir almacenamiento local**: Arrastra y suelta o copia/pega (mover `Ctrl+X`→`Ctrl+V` / copiar `Ctrl+C`→`Ctrl+V`) desde el Explorador de Windows al explorador integrado para cifrar nombres y contenidos en memoria y subirlos directamente a Google Drive: invisibles para Google (protegiéndote frente a falsos positivos de escaneo automático y suspensiones de cuenta) y sin consumir espacio local para los archivos ni siquiera en transferencias masivas desde discos HDD/SSD externos (en local solo se guardan pequeños datos de gestión como registros de operación, estado de sincronización e índice de búsqueda). Mover y copiar dentro de una bóveda se completa en la nube (`0` bytes descargados).
- **Cuando también quieras conservar archivos en local, usa simplemente el Explorador de archivos de Windows (estado en línea / sin conexión (☁/✓) y ocultación en 1 clic)**: Integrado por bóveda en el Explorador de archivos de Windows para que puedas guardar copias locales cuando lo necesites. Disfruta del estado real en línea (solo en la nube ☁) / sin conexión (guardado en el PC ✓) y del clic derecho **«Liberar espacio»** —algo que Cryptomator + Google Drive para escritorio no podían ofrecer—, con desbloqueo automático diario y bloqueo con ocultación en 1 clic al ausentarte o compartir pantalla (el panel **«Actividad reciente»** del área de notificación también muestra los nombres reales descifrados).
- **Arquitectura de doble montaje por bóveda (Unidad USB virtual `D:`/`Z:` de 0 bytes en SSD + Modo Estándar sin controladores) y compatibilidad con Cryptomator**: El **modo Estándar** predeterminado usa la Cloud Files API nativa de Windows 11 (`cldapi.dll`) sin controladores extra, sin Google Drive para ordenadores y sin permisos de administrador. Al instalar por separado la biblioteca open-source **`Dokan` Library v2**, puedes activar el **modo Unidad USB virtual (`D:`–`Z:`)** fuera de «Este equipo» con **0 bytes de consumo de archivos en el SSD local** (descifrado en RAM por bloques de 32 KiB para video, edición directa <= 16 MiB y subida en flujo de copias nuevas > 16 MiB; para sobrescrituras parciales > 16 MiB, guarda primero en el PC y luego copia). Disponible en **12 idiomas** en Microsoft Store y compatible con **Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** (no admite `SIV_CTRMAC`).

SO compatible: **Windows 11 (64 bits)** | Nube compatible: **Google Drive**.

> **Identificación del producto (aviso de no afiliación)**: CryptDrive es una aplicación independiente para Windows desarrollada por el desarrollador independiente `hinatamaxxx`. No tiene relación alguna con «abylon CRYPTDRIVE» de abylonsoft, Google LLC (Google Drive) ni Skymatic GmbH (Cryptomator).

---

## Descarga (Microsoft Store)

La distribución oficial es a través de **Microsoft Store** (descarga gratuita + complemento de compra única dentro de la app): https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Descarga gratuita + compra única (pago único, sin suscripción)**: Descárgala gratis y haz clic en **«Probar demo»** en el asistente inicial para abrir directamente la bóveda de demostración en línea (de solo lectura) sin configurar clave OAuth ni iniciar sesión en Google. Para usar tus propias bóvedas, realiza primero la comprobación rápida de la clave OAuth antes de comprar y luego adquiere el complemento permanente de pago único dentro de la app (sin cuotas mensuales) para iniciar sesión con Google, comprobar lectura/escritura en Google Drive y usar tu propio Google Drive (plan gratuito o planes amplios como `Google AI Plus / Pro / Ultra`, etc.) tal cual, con todas las funciones desbloqueadas y sin límites de bóvedas, archivos ni capacidad.
- **Sin permisos de administrador y actualizaciones automáticas**: La versión de Microsoft Store se instala sin privilegios de administrador y se actualiza automáticamente. Permitida para uso personal, empresarial y comercial.
- **Configuración única de Google Drive API solo para usar tus propias bóvedas**: Para probar la demo no necesitas configuración. Al usar tus propias bóvedas, solo la primera vez creas una clave OAuth personal para «Aplicación de escritorio» (JSON, gratis, ~5–10 min) en tu propio proyecto de Google Cloud. Puedes seguir la [Guía de configuración de Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=es) ([Markdown en japonés](../google-api-setup-guide.md)) o simplemente copiar y pegar el prompt en la extensión de Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).

---

## Vistas previas (GIF)

### 1. Cifra y sube archivos directamente a Google Drive sin consumir almacenamiento local

Los archivos se cifran en memoria y se envían en streaming directamente a Google Drive sin crear copias temporales en el almacenamiento local. Incluso al transferir archivos enormes desde un SSD o HDD externo, no llena la unidad C: (en local solo se guardan registros, estado de sincronización e índice de búsqueda).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-es-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-es.gif" alt="Arrastrar y soltar archivos en el explorador integrado para carga directa cifrada sin copias temporales locales" width="840">
  </picture>
</p>

### 2. Integración con el Explorador de archivos de Windows y bloqueo/ocultación en 1 clic

Usa el desbloqueo automático a diario como una unidad externa y bloquea en 1 clic al alejarte o compartir pantalla para ocultar la bóveda al instante del Explorador de archivos.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-es-dark.gif">
    <img src="../assets/gifs/lock-and-tray-es.gif" alt="Integración con el Explorador de archivos de Windows y demostración de bloqueo y ocultación en 1 clic" width="840">
  </picture>
</p>

### 3. Cifrado local automático AES-256 de nombres de archivo (`.c9r`) y contenido

Antes de subir, CryptDrive cifra automáticamente en tu PC los nombres de archivo (AES-SIV) y el contenido (AES-256-GCM en bloques de 32 KiB). Gracias a la compatibilidad con Cryptomator Vault Format 8, también puedes abrir la misma bóveda en tu teléfono.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-es-dark.gif">
    <img src="../assets/gifs/cipher-transform-es.gif" alt="Cómo los nombres y contenidos se transforman localmente en texto cifrado .c9r antes de guardarse en Google Drive" width="840">
  </picture>
</p>

### 4. Cambio instantáneo de tema Claro / Oscuro (interfaz nativa en 12 idiomas)

Desde **General → Apariencia (tema)** puedes cambiar al instante el tema Claro/Oscuro de todas las ventanas abiertas y del panel del área de notificación con un solo clic.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-es.gif" alt="Cambio con un clic entre modo claro y modo oscuro desde la configuración de la aplicación" width="840">
</p>

---

## Sitio web oficial y documentación

- **Sitio web oficial (resumen, comparativa y FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=es
- **Guía de configuración de Google Drive API (~5–10 min, ilustrada)**: [Versión web](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=es) / [Markdown (japonés)](../google-api-setup-guide.md)
- **Guías prácticas y artículos (8 artículos)**: [Índice de guías](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=es)
  - [Cómo montar Google Drive cifrado como unidad USB virtual (D:/Z:) con 0 bytes en SSD en Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=es)
  - [Flujo de trabajo con bóveda cifrada para liberar un SSD lleno de imágenes de IA, videos y fotos](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=es)
  - [Cómo guardar datos personales sensibles y archivos privados cifrados en Google Drive | Libera almacenamiento local ocultando los nombres de archivo](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=es)
  - [Cómo ocultar carpetas privadas antes de compartir pantalla o ausentarte | Bóveda con bloqueo en 1 clic](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=es)
  - [Cómo cifrar Google Drive en Windows 11 | Guía práctica de cifrado del lado del cliente](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=es)
  - [¿Se puede poner contraseña a una carpeta de Google Drive? Límites oficiales y soluciones seguras](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=es)
  - [Cómo usar bóvedas de Cryptomator en Windows sin WinFsp ni apps de sincronización | Windows Cloud Files API directa](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=es)
  - [Comparativa de software de cifrado para Google Drive en Windows | CryptDrive, Cryptomator, VeraCrypt y OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=es)
- **Soporte y solución de problemas**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=es
- **Formulario de contacto y sugerencias**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=es
- **Política de privacidad**: [Política de privacidad (web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=es) / [docs/privacy.html](../privacy.html)
- **Arquitectura técnica**: [docs/architecture.md](../architecture.md)
- **Guía de configuración para agentes de IA**: [AGENTS.md](../../AGENTS.md)

---

## Primeros pasos (4 pasos)

1. **Prepara tu clave de conexión de Google (JSON) (solo la primera vez, gratis, ~5–10 min)**
   Crea una clave OAuth de tipo «Aplicación de escritorio» en tu propio proyecto de Google Cloud. Sigue la [Guía de configuración de Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=es) ([Markdown](../google-api-setup-guide.md)) o pega el prompt en la extensión de Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).
2. **Conecta con Google Drive**
   Abre el asistente desde **«Abrir guía de conexión a Google Drive…»** (o desde **«Cuenta»** en Configuración), selecciona el archivo JSON descargado (o pulsa **«Ingresar ID manualmente»** para introducir el ID de cliente y el secreto) y haz clic en **«Registrar y verificar clave»** / **«Registrar e iniciar sesión en Google»**. Al iniciar sesión aparecerá un modal guía en 3 pasos; cuando el navegador (sincronizado con el idioma de CryptDrive) muestre «Google no ha verificado esta aplicación», elige **Configuración avanzada** → **Ir a (nombre de la app)** → **marca el permiso de Google Drive y pulsa Continuar**. Puedes añadir más cuentas de Google desde **«+ Agregar cuenta de Google…»** en la misma pantalla y mantener sesión iniciada en varias cuentas simultáneamente.
3. **Prepara una bóveda**
   - **Crear una nueva**: Pulsa **«Crear nueva bóveda»** arriba a la derecha y completa 3 pasos: (1) Nombre → (2) Ubicación (predeterminada `/My Drive/CryptDrive`) → (3) Contraseña (mínimo 8 caracteres). Guarda bien la **clave de recuperación** que aparece al finalizar.
   - **Importar una bóveda existente en Google Drive**: Pulsa **«Importar bóveda existente»** → **«Buscar bóvedas en Google Drive»** para localizar directamente bóvedas Cryptomator existentes.
   - **Migrar una bóveda local de Cryptomator**: Usa **«Migrar una bóveda de esta PC a Google Drive»** para subirla ya cifrada (no elimina la bóveda original).
   - *Recomendación*: **Crea una sola bóveda y organiza subcarpetas dentro como si fuera una unidad D:** para gestionar todo con una única contraseña.
4. **Desbloquea y abre**
   Haz clic en **«Desbloquear»** en la tarjeta de la bóveda, introduce tu contraseña y pulsa **«Abrir en CryptDrive»** para empezar de inmediato.

---

## Interfaz de la aplicación

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/es/explorer-dark.webp">
        <img src="../assets/screenshots/es/explorer.webp" alt="Explorador integrado">
      </picture>
      <br><strong>Explorador integrado</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/es/vaults-dark.webp">
        <img src="../assets/screenshots/es/vaults.webp" alt="Lista de bóvedas y desbloqueo automático">
      </picture>
      <br><strong>Lista de bóvedas y desbloqueo automático</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/es/transfer-dark.webp">
        <img src="../assets/screenshots/es/transfer.webp" alt="Gráfico de velocidad y progreso de transferencia">
      </picture>
      <br><strong>Gráfico de velocidad y progreso de transferencia</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/es/activity-dark.webp">
        <img src="../assets/screenshots/es/activity.webp" alt="Actividad reciente y almacenamiento en el área de notificación">
      </picture>
      <br><strong>Actividad reciente y almacenamiento en el área de notificación</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/es/vault-dark.webp">
        <img src="../assets/screenshots/es/vault.webp" alt="Configuración de la bóveda y clave de recuperación">
      </picture>
      <br><strong>Configuración de la bóveda y clave de recuperación</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/es/general-dark.webp">
        <img src="../assets/screenshots/es/general.webp" alt="Tema visual y configuración de 12 idiomas">
      </picture>
      <br><strong>Tema visual y configuración de 12 idiomas</strong>
    </td>
  </tr>
</table>

### Ventana de configuración (navegación izquierda)

- **Bóvedas**
  Agrupa las tarjetas de bóvedas registradas en secciones plegables por cuenta de Google en orden de registro. Con varias cuentas iniciadas a la vez, puedes desbloquear y usar bóvedas de distintas cuentas en paralelo sin cambiar de cuenta. Arriba incluye **«Bloquear todas las bóvedas»**, **«Importar bóveda existente»** y **«Crear nueva bóveda»**. Cada tarjeta agrupa estado, ruta local, botones de acción (**«Desbloquear»** / **«Bloquear»**, **«Abrir en CryptDrive»**, **«Abrir en el Explorador de archivos»**, **«Configuración»**) y el interruptor **«Desbloquear automáticamente en esta PC»**.
- **Cuenta**
  Admite inicio de sesión simultáneo en múltiples cuentas de Google, mostrando correo, espacio libre y número de bóvedas de cada cuenta. Añade cuentas con **«+ Agregar cuenta de Google…»** (con modal guía OAuth en 12 idiomas y 3 pasos), abre el menú **«⋯»** en la esquina superior derecha de cada tarjeta para **«Cerrar sesión…»** (bloquea primero solo las bóvedas desbloqueadas de esa cuenta) o **«Quitar cuenta…»** (elimina bóvedas registradas, claves de desbloqueo automático, índices de búsqueda y carpetas locales de esa cuenta sin tocar los datos cifrados en Google Drive), vuelve a iniciar sesión o reemplaza la clave JSON de Google API compartida.
- **General**
  Ofrece **«Apariencia (tema)»** (Claro / Oscuro / Automático, cambio inmediato), idioma de interfaz (12 idiomas: 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), inicio automático al iniciar sesión en Windows, acción al hacer clic en el icono del área de notificación, interruptor del diálogo de confirmación al eliminar en el Explorador de CryptDrive y acceso directo al Administrador de credenciales de Windows.
- **Actualizaciones**
  Muestra la versión actual y el estado de actualizaciones (la versión de Microsoft Store se actualiza automáticamente).
- **Acerca de**
  Consulta la versión, compatibilidad, guía de configuración, términos de licencia de CryptDrive y avisos de terceros dentro de la app.

### Icono del área de notificación y panel «Actividad reciente»

- **Comportamiento predeterminado**: Clic izquierdo o derecho abre el panel vertical estilo OneDrive de Windows 11 en el área de notificación; doble clic izquierdo abre el Explorador de CryptDrive (personalizable en **«General»**).
- **Actividad reciente**: Muestra transferencias en curso e historial reciente (subidas, descargas, guardar en PC, mover, copiar, renombrar, eliminar y errores) ordenado por más reciente. El historial solo se mantiene en memoria y se borra al bloquear la bóveda. En la parte inferior muestra el espacio disponible de cada cuenta de Google conectada.

---

## Uso diario

### Explorador de CryptDrive

Gestiona tus bóvedas con la experiencia habitual del Explorador de archivos de Windows 11 (pestañas, barra de direcciones, Panel de navegación, 7 modos de vista, `F2` renombrar, `Delete` eliminar, selección por marco [aditiva con casillas de elementos activadas], `Ctrl+N` nueva ventana, `Ctrl+F` búsqueda, `Ctrl+L` para ver la ruta local real y contraste claro/oscuro Windows 11 Fluent 2).

- **Subidas**: Arrastrar y soltar, **«Agregar archivos…»**, **«Agregar carpeta…»** o `Ctrl+V` desde el Explorador de archivos de Windows. Se cifran y suben directamente sin crear copias temporales en el almacenamiento local. La ventana de transferencia con gráfico de velocidad y barra fluida a 60 fps permite pausar, reanudar o cancelar, y continúa aunque cierres el explorador. Durante la transferencia, las API nativas de Windows impiden la suspensión automática, verifican el espacio libre local y en Google Drive y advierten antes de apagar o reiniciar.
- **Mover y copiar dentro de la bóveda**: Arrastrar, `Ctrl+X` → `Ctrl+V` o `Ctrl+C` → `Ctrl+V`. Se ejecuta en la nube sin descargar ni volver a subir. También puedes pegar elementos copiados en el Explorador de archivos de Windows.
- **Abrir archivos**: Abre videos, audios y documentos con tus apps predeterminadas (los archivos solo en línea se descargan mostrando progreso y los cambios se sincronizan de vuelta).
- **Guardar en PC…**: Descifra y exporta archivos o carpetas seleccionados a cualquier carpeta local (verifica primero el espacio libre y evita sobrescribir usando `Nombre (2)`).
- **Eliminación y sincronización entre dispositivos**: La eliminación se confirma y ejecuta de forma no optimista, moviendo archivos (y el contenido de carpetas con progreso archivo por archivo) a la Papelera de Google Drive (recuperables en 30 días, mostrados con su nombre cifrado `.c9r`). Los cambios de otros dispositivos se comprueban cada minuto y las ediciones simultáneas conservan ambas copias sin sobrescribir. Archivos temporales como `desktop.ini`, `Thumbs.db`, `.DS_Store`, bloqueos de Office (`~$*`, etc.), `*.tmp`, `*.crdownload` y `*.part` se excluyen automáticamente.

### Explorador de archivos nativo de Windows (Uso recomendado: Modo Estándar vs. Unidad USB virtual)

Las bóvedas desbloqueadas se manejan directamente desde el Explorador de archivos de Windows y desaparecen al instante al bloquearse. Como el modo de montaje se configura **por cada bóveda**, recomendamos elegir el adecuado según el tipo de archivos:

- **Modo Estándar (Integración en el Explorador · predeterminado) = «Uso diario y archivos editables»**: Ideal para documentos cotidianos (Word / Excel / PowerPoint), notas, anotaciones en PDF, proyectos en curso, documentos con acceso sin conexión y PCs donde no quieras instalar controladores adicionales (Dokan). Solo los archivos abiertos se guardan en caché local, así que reabrir y guardar rinde como un SSD local y permite sobrescribir archivos de más de 16 MiB sin restricciones (haz clic derecho en **«Mantener siempre en este dispositivo»** o **«Liberar espacio»** para alternar en cualquier momento).
- **Modo Unidad USB virtual (`D:`–`Z:`, con Dokan instalado aparte) = «Vídeos, libros electrónicos escaneados y copias de seguridad»**: Ideal para videotecas (películas y grabaciones con avance rápido fluido), libros electrónicos y cómics escaneados/digitalizados (abriendo archivos grandes PDF / ZIP / CBZ directamente desde tu visor), archivos de imágenes de IA generativa o fotografías, y copias de seguridad poco modificadas. Descifra al vuelo en RAM únicamente los bloques de 32 KiB necesarios, de modo que incluso abrir decenas de GB consume **0 bytes de archivos en el SSD local**, sin tener que usar «Liberar espacio» ni dejar cachés descifrados tras bloquear.
- **Uso combinado recomendado y consejo para subidas masivas**: Combina dos bóvedas desbloqueadas a la vez —por ejemplo, **«Uso diario y documentos» en Modo Estándar** y **«Vídeos, libros digitalizados y copias de seguridad» en Modo USB virtual (`Z:`)**— para aprovechar lo mejor de cada modo (mover entre dos bóvedas distintas requiere descifrar y volver a cifrar porque cada una tiene su propia clave maestra, así que agrupa los archivos afines en carpetas dentro de la misma bóveda). Además, **para subir cientos de archivos en lote, arrastra y suelta (o pega) directamente en el «Explorador de CryptDrive» de arriba en lugar de copiar mediante `Z:` o la carpeta integrada**: comprueba en paralelo las carpetas de destino existentes (hasta 6 a la vez) sin doble escritura en SSD y evita las lecturas de iconos del Explorador de Windows o los escaneos en segundo plano de Windows Defender, logrando la transferencia más rápida y estable.

---

## Desbloqueo y seguridad

- **Gestión y fortaleza de la contraseña**: Tu contraseña nunca se guarda ni sale de tu PC. Una copia local del archivo de clave (`masterkey.cryptomator`) se protege con Windows DPAPI para verificación rápida. Al crear una bóveda se exigen al menos 8 caracteres, y recomendamos encarecidamente una **frase de contraseña larga de varias palabras o una cadena aleatoria de un gestor de contraseñas** para resistir intentos de fuerza bruta sin conexión.
- **Desbloquear automáticamente en esta PC (activado por defecto al crear/desbloquear/importar)**: Al activarlo, se guarda la clave de desbloqueo (no tu contraseña) en el Administrador de credenciales de Windows (protegido por DPAPI) como `CryptDrive: <Nombre>` (dado que **«Desbloquear automáticamente en esta PC la próxima vez»** viene marcada por defecto en los cuadros de creación, desbloqueo e importación, desmárcala o apaga el interruptor en la tarjeta de la bóveda en equipos portátiles o compartidos; volver a activarlo en la tarjeta siempre solicita confirmar la contraseña).
- **Bloquear**: Bloquea en 1 clic si no hay transferencias activas ni otra app usando archivos (incluidos identificadores de lectura como reproducción de video). Borra con ceros los bytes de la clave en memoria y oculta la entrada del Panel de navegación y los marcadores solo en línea (eliminando la carpeta local únicamente cuando no quedan datos locales). Las claves de desbloqueo automático se conservan en el Administrador de credenciales al bloquear (para eliminarlas, desactiva **«Desbloquear automáticamente en esta PC»** en la tarjeta o quita la bóveda/cuenta). Los archivos abiertos o fijados permanecen descifrados en `%USERPROFILE%\CryptDrive` tras el bloqueo: libéralos con clic derecho **«Liberar espacio»** o bloquea Windows con `Win+L` al ausentarte.
- **Modelo de amenazas, límites y base de seguridad verificable en 4 capas (detalles en [SECURITY.md](../../SECURITY.md))**: Dado que `masterkey.cryptomator` reside en Google Drive, la confidencialidad depende de la fortaleza de la contraseña (no se admite cifrado basado en llave de hardware o passkey). Fechas de modificación, tamaños, conteos y el nombre de la carpeta de la bóveda no están cifrados, y no es posible detectar borrados, reversiones o intercambios de texto cifrado por un atacante con acceso de escritura a Google Drive. El alcance OAuth es acceso completo a Drive (`drive`). Aunque no se ha realizado una auditoría manual pagada de código o criptografía por terceros, la transparencia y la seguridad se respaldan en 4 capas verificables: ① **Revisión oficial de Microsoft Store y distribución exclusiva mediante MSIX firmado por Microsoft** (sin `.exe` independientes fuera de la Store), ② **Código fuente completo público en GitHub y reporte privado de vulnerabilidades en [SECURITY.md](../../SECURITY.md)**, ③ **GitHub Secret Scanning (Push Protection) y supervisión continua de vulnerabilidades con Dependabot**, y ④ **Cero servidores del desarrollador** (comunicación HTTPS directa PC ⇄ API oficial de Google y verificación automatizada con vectores de prueba RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8).
- **Clave de recuperación (`XXXX-XXXX-…`)**: Permite desbloquear y restablecer la contraseña si la olvidas. Consúltala en cualquier momento en **«Configuración»** → **«Mostrar clave de recuperación…»** (pide confirmar contraseña); al copiarla se evita el historial y la sincronización en la nube del portapapeles de Windows.
- **Cambio de contraseña y archivos `.bkup`**: Solo reescribe el archivo de clave, por lo que termina al instante. Siguiendo la especificación de Cryptomator, conserva el respaldo previo (`masterkey.cryptomator.XXXXXXXX.bkup`). Si sospechas filtración de contraseña, crea una bóveda nueva y migra tus datos en lugar de solo cambiar la contraseña.
- **Quitar o eliminar bóveda (confirmación en 2 pasos)**: **«Quitar de la lista…»** elimina el registro, la clave de desbloqueo automático, la integración con el Explorador y la carpeta local en esta PC (incluidos archivos sin conexión), dejando intacta la bóveda en Google Drive. **«Eliminar bóveda…»** (botón rojo) solicita confirmar la contraseña y escribir manualmente `delete my data` para enviarla a la Papelera de Google Drive y limpiar los archivos locales.

---

## Migración y coexistencia con Cryptomator

CryptDrive lee y escribe Vault Format 8 (`SIV_GCM`) sin conversión, por lo que **no es una migración irreversible**. Puedes usar la misma bóveda con CryptDrive en Windows y con Cryptomator en macOS, Linux y teléfonos móviles.

| Elemento | Especificación compatible con Cryptomator |
| --- | --- |
| Nombres de archivo | Cifrado AES-SIV (`.c9r`); nombres de más de 220 caracteres se dividen en carpetas `.c9s` |
| Contenido de archivos | AES-256-GCM (bloques de 32 KiB) |
| Estructura de carpetas | `dir.c9r` con respaldo `dirid.c9r` |
| Archivo de clave maestra | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap); cambiar contraseña en cualquier app sigue siendo compatible |
| Respaldos de clave | `masterkey.cryptomator.XXXXXXXX.bkup` (primeros 4 bytes de SHA-256); se conservan los respaldos existentes |
| Clave de recuperación | **Formato visual distinto** (Cryptomator usa 44 palabras en inglés; CryptDrive usa código alfanumérico `XXXX-XXXX-…`). Ambos representan la misma clave subyacente, por lo que las claves de 44 palabras siguen funcionando en Cryptomator |

Las primitivas criptográficas (scrypt, AES-SIV, RFC 3394, etc.) se verifican mediante pruebas automatizadas frente a vectores de prueba RFC públicos. Consulta [docs/architecture.md](../architecture.md).

---

## Límites de Google Drive

Especificaciones vigentes a noviembre de 2026. Consulta [Límites de uso de Google Drive API](https://developers.google.com/workspace/drive/api/guides/limits) para valores actualizados.

| Límite | Valor | Impacto en CryptDrive |
| --- | --- | --- |
| Cuota de subida | Hasta 750 GB al día por cuenta | Migraciones grandes se dividen en varios días (se puede reanudar tras ~24 horas) |
| Capacidad | Almacenamiento de la cuenta de Google (compartido con Gmail y Fotos) | El espacio libre se muestra en **«Cuenta»** y en el panel del área de notificación |
| Tamaño máximo por archivo | Hasta 5 TB por archivo | Sin límite práctico |
| Límite de usuarios (app no verificada) | Hasta 100 usuarios en total | Suficiente para uso personal, familiar o de grupos pequeños |
| Caducidad de sesión | 7 días si el estado de publicación es «Prueba» | Sigue la guía y pásalo a **«En producción»** para no volver a iniciar sesión |
| Costo de API | Gratis para uso normal | Sin cargos mientras no vincules una cuenta de facturación |

---

## Privacidad, desinstalación y solución de problemas

### Privacidad

En la integración actual con Google Drive, CryptDrive no utiliza servidores del desarrollador; los datos de tu bóveda viajan directamente por HTTPS entre tu PC y Google Drive API (aparte, envía solicitudes de solo lectura `GET`/`HEAD` sin datos de usuario a GitHub Pages para la página de finalización de sesión, comprobación de acceso a la guía, `ai-prompts.json` y archivos de la bóveda demo previa a la compra. En Microsoft Store, la compra y verificación de licencia usan únicamente Microsoft Store y la API nativa `Windows.Services.Store`, sin servidores del desarrollador). Los tokens OAuth y copias de clave se protegen con Windows DPAPI, los índices de búsqueda locales con AES-256-GCM y no se envía telemetría ni analítica. *(Nota: Si futuras actualizaciones añaden integraciones como OneDrive, los mecanismos de autenticación o red podrían cambiar y se informarán en las notas de actualización y en la Política de privacidad.)* Consulta la [Política de privacidad](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=es) ([docs/privacy.html](../privacy.html)).

### Desinstalación

Desinstala desde **Configuración → Aplicaciones → Aplicaciones instaladas** de Windows. Tus bóvedas cifradas en Google Drive permanecerán intactas.

En la versión de Microsoft Store, tras desinstalar permanecen las **claves de desbloqueo automático en el Administrador de credenciales** y los **archivos descifrados locales en `%USERPROFILE%\CryptDrive`**. Si no los necesitas, desactiva **«Desbloquear automáticamente en esta PC»** en cada tarjeta antes de desinstalar (o usa **«⋯» → «Quitar cuenta…»** en **«Cuenta»** para borrar juntos las claves y carpetas locales de esa cuenta), o elimínalos manualmente después en el Administrador de credenciales (`CryptDrive:`) y en `%USERPROFILE%\CryptDrive`.

### Solución de problemas

| Síntoma | Causa común y solución |
| --- | --- |
| `redirect_uri_mismatch` | El tipo de cliente OAuth no es **«Aplicación de escritorio»** |
| `access_denied` / app bloqueada | El estado sigue en «Prueba» — pulsa **«Publicar aplicación»** en Público |
| La sesión caduca a los ~7 días | El estado de publicación sigue en «Prueba» |
| No se concedió acceso a Google Drive | Se desmarcó la casilla de permiso de Google Drive en la pantalla de consentimiento |
| Límite diario de subida alcanzado | Tope de 750 GB/día de Google Drive — reintenta tras ~24 horas |
| Aviso «Carpeta/Archivo en uso» al sobrescribir en Unidad USB virtual | Sobrescribir en una carpeta abierta en el Explorador de archivos (especialmente con instaladores grandes `.exe` / `.msi`) puede coincidir con el análisis de Windows Defender o la lectura de iconos. Espera unos segundos (hasta unas decenas de segundos en archivos grandes) y pulsa **Reintentar**, o cierra la carpeta de destino antes de copiar |

Los registros diarios de la versión de Microsoft Store se guardan en `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`.

---

## Historial de versiones

*Lanzado tras la fase de prototipos y reescritura total v0.7–v0.18 (2026/10–11), eliminando dependencias externas en favor de un motor de cifrado en C# puro e integración nativa con Windows 11.*

- **v1.1.7** (2026/12/21): Se unificó y aligeró la gestión interna de estado entre el modo Estándar y el modo Unidad USB virtual, mejorando la precisión de detección de cambios en sincronizaciones paralelas; se reforzó la protección de exclusión de enlaces simbólicos y junctions externos en modo Estándar, la eliminación prioritaria de archivos temporales de visualización y la capacidad de respuesta al cerrar la app o apagar Windows, así como el borrado en memoria de claves al detener el puente.
- **v1.1.6** (2026/12/20): Reforzado el borrado en memoria (puesta a cero) durante la escritura en streaming de archivos grandes en unidades USB virtuales y el procesamiento de nombres de archivo cifrados; mejorada la recuperación ante fallos parciales al expandir carpetas en el modo Estándar, la verificación criptográfica de encabezados al sincronizar archivos vacíos y la protección al eliminar nombres largos (.c9s) o carpetas con nombres especiales.
- **v1.1.5** (2026/12/20): Reintento automático y guardado de copia de conflicto ante cortes breves o conflictos al guardar en unidades USB virtuales, montaje con protección contra escritura para carpetas compartidas de solo lectura y protección de archivos movidos durante la eliminación de carpetas; lectura anticipada más estable en reproducción de vídeo, sincronización de cambios más ágil con muchas carpetas y mejor control de reintentos ante errores.
- **v1.1.4** (2026/12/19): Comprobación de actualizaciones de Microsoft Store desde la app y «Actualizar y reiniciar» seguro (protege transferencias activas y archivos abiertos, detecta actualizaciones externas de Store y reinicia limpiamente); notas de desinstalación ampliadas en la Política de privacidad.
- **v1.1.3** (2026/12/19): Mejor compatibilidad con nombres NFD de Cryptomator en macOS / iOS, fechas anteriores a 1601 y recuperación automática de archivos de estado locales dañados.
- **v1.1.2** (2026/12/19): Accesos del menú Inicio alineados 1:1: «CryptDrive» abre Configuración y «CryptDrive Explorer» abre el explorador integrado.
- **v1.1.1** (2026/12/19): Restauración en línea mejorada de licencias de Microsoft Store tras instalar en otro PC o usar «Restaurar compra».
- **v1.1.0** (2026/12/18): Nuevo modo Unidad USB Virtual (Dokan, D:–Z:) con 0 bytes de SSD local; botón borrar búsqueda (×), detección automática de bóvedas eliminadas/en papelera, regreso al primer plano tras el inicio de sesión y diseño de Configuración 16:9.
- **v1.0.3** (2026/12/14): Lanzamiento inicial en Microsoft Store (12 idiomas, Bóveda Demo de solo lectura sin configuración, verificación OAuth previa a la compra y prompt gratuito con IA).

---

## Desarrolladores y licencia

### Compilar desde el código fuente (requiere .NET 10 SDK)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Paquete MSIX e imágenes para Microsoft Store
```

Para configurar con ayuda de un agente de IA, consulta [AGENTS.md](../../AGENTS.md).

### Licencia

El código fuente es público. Cualquiera puede inspeccionarlo y auditarlo, y **eres libre de compilar CryptDrive desde el código fuente para tu propio uso, personal o comercial** ([LICENSE.txt](../../LICENSE.txt)). La versión de Microsoft Store también está permitida para uso personal y empresarial.

Sin embargo, queda prohibido distribuir, publicar, compartir o vender ejecutables compilados, instaladores, paquetes o versiones modificadas a terceros. Las compilaciones propias no se actualizan automáticamente; para actualizaciones automáticas y uso inmediato, obtén CryptDrive en Microsoft Store.

CryptDrive se proporciona **«TAL CUAL» (AS IS)** sin garantías de ningún tipo; sin embargo, esta limitación no se aplica a los daños causados por dolo o negligencia grave del titular de los derechos de autor, ni en los casos en que la exención o limitación de responsabilidad no esté permitida por la Ley de Contratos de Consumo de Japón u otras leyes imperativas de protección al consumidor aplicables. Cuando el titular de los derechos de autor sea responsable por negligencia leve conforme a la Ley de Contratos de Consumo de Japón u otras leyes aplicables, dicha responsabilidad se limita al importe efectivamente pagado por la licencia del software. Es responsabilidad exclusiva del usuario mantener copias de seguridad independientes de los archivos importantes en otros medios (consulta [LICENSE.txt](../../LICENSE.txt) y la [Política de privacidad](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=es)).

Los componentes de terceros utilizados internamente (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) se rigen por sus respectivas licencias MIT ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt); los binarios nativos del tiempo de ejecución de Windows del paquete autónomo bajo las licencias de redistribución Microsoft .NET Library / Windows SDK; la biblioteca opcional `Dokan` Library v2 [`dokan2.dll` / `dokan2.sys`] para el modo de unidad USB virtual no está incluida y la instala por separado el usuario que desee utilizarla). El motor de cifrado, el cliente Google Drive API v3 y el Explorador de CryptDrive (`src/CryptDrive/Explorer`) están implementados en C# a partir de especificaciones públicas, el tema WPF Fluent de .NET 10 (MIT) y las API públicas de Windows (consulta [docs/architecture.md](../architecture.md)).
