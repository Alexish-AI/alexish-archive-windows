export default {
  groups: [
    { title: "Primeros pasos", ids: ["start", "import", "update"] },
    { title: "Búsqueda y lectura", ids: ["search", "chats", "dates", "zoom", "missing"] },
    { title: "Organización de materiales", ids: ["projects", "library", "memory", "archive"] },
    { title: "Fiabilidad y traslado", ids: ["journal", "conflicts", "backup", "storage", "diagnostics"] },
    { title: "Ajustes y acceso", ids: ["settings", "access", "llm"] }
  ],
  topics: {
    start: {
      title: "Instalación y primer inicio",
      summary: "El archivo funciona en este equipo y guarda conversaciones, archivos adjuntos y ajustes en una carpeta local. Para el uso habitual no necesita modelos ni conexión de red.",
      steps: [
        "Ejecuta el instalador de Alexish Archive con tu cuenta de Windows, elige el idioma y la carpeta del programa. No hacen falta permisos de administrador para instalar en tu perfil.",
        "Sigue el asistente de configuración: elige un tema y una carpeta de datos independiente y, si quieres, activa la importación automática, las copias de seguridad y los modelos. Los pasos opcionales se pueden omitir con «Configurar más tarde».",
        "Cuando elijas un navegador se abrirá la sección «Búsqueda». Puedes volver a abrir el asistente en «Ajustes» → «General» con «Ejecutar asistente de configuración».",
        "Cerrar la pestaña no detiene el archivo: sigue funcionando en la bandeja del sistema. Para salir por completo usa el icono de la bandeja; al salir se detienen el servicio y PostgreSQL.",
        "El botón ⓘ junto al título de una sección o la tecla F1 abre las instrucciones de la sección actual. El botón «Volver a» regresa al mismo lugar y conserva los filtros, la selección y el desplazamiento."
      ],
      note: "La instalación necesita un disco local de Windows con permisos de archivo. No se admiten carpetas de red ni vínculos simbólicos.",
      keywords: ["instalación", "primer inicio", "asistente", "bandeja", "F1", "ayuda", "instalar"]
    },
    import: {
      title: "Importar exportaciones",
      summary: "El archivo admite exportaciones oficiales de ChatGPT, Claude, DeepSeek, Gemini y Grok, además de su propio formato Archive. La importación se realiza en local.",
      steps: [
        "Abre «Ajustes» → «Importación y recolección» y pulsa «Importar exportación». Elige el origen y el archivo: ChatGPT y Claude aceptan ZIP o JSON, DeepSeek necesita un ZIP versión 3, Gemini requiere Google Takeout con el historial de actividad en HTML en ruso y Grok necesita un ZIP de xAI.",
        "Indica un nombre de cuenta permanente. Usa nombres distintos para cuentas distintas y conserva el nombre anterior al volver a importar la misma cuenta.",
        "Para vigilar carpetas automáticamente, pulsa «Importación automática» en la misma sección, añade carpetas locales, indica si hace falta la cuenta de cada carpeta, elige qué hacer con el archivo original y pulsa «Guardar ajustes».",
        "Activa «Activar importación automática» y, si quieres, las notificaciones, y pulsa «Comprobar descargas». «Detener comprobación» interrumpe el recorrido actual y «Pausar importación automática» detiene los nuevos trabajos automáticos.",
        "Consulta el avance en «Cola e historial», los originales en «Originales» y las actualizaciones en disputa en «Conflictos»."
      ],
      note: "La carpeta «Descargas» es de solo lectura para el archivo: no se pueden mover archivos fuera de ella ni guardar archivos en ella. De los ZIP mixtos de Gemini y xAI solo se guarda la parte permitida.",
      keywords: ["importar", "exportación", "importación automática", "descargas", "chatgpt", "claude", "deepseek", "gemini", "grok", "archive"]
    },
    search: {
      title: "Chats y búsqueda",
      summary: "La búsqueda general encuentra chats, mensajes, adjuntos, memoria, proyectos, bibliotecas y eventos técnicos dentro de los registros disponibles.",
      steps: [
        "En «Búsqueda», escribe palabras o una frase. El modo «Palabras y frases» usa el índice de texto completo de PostgreSQL; «Texto exacto / código» busca una aparición literal, incluidos signos y fragmentos de código.",
        "Despliega «Filtros» a la izquierda y, si hace falta, limita el tipo, formato, nombre, tamaño, fechas, modelo, origen, proyecto o visibilidad en el archivo. Las condiciones se aplican al instante.",
        "Pulsa «Buscar» o Intro. El número de resultados y el avance aparecen sobre la lista; «Cancelar búsqueda» detiene una consulta larga.",
        "Selecciona una fila para abrir el material en «Vista previa». Para un fragmento encontrado usa el resaltado y el botón «Abrir chat» o «Abrir en vista previa».",
        "Guarda una combinación útil de condiciones con «Guardar conjunto»; puedes tener hasta 20 conjuntos en la lista «Conjunto de búsqueda». «Restablecer filtros» borra las condiciones."
      ],
      note: "La sección «Chats» tiene filtros por origen, modelo y categoría. En «Búsqueda» hay además un modo «Con LLM»: envía la pregunta y los extractos solo al modelo elegido y solo tras confirmarlo.",
      keywords: ["búsqueda", "chats", "filtros", "buscar", "fts", "exacta", "conjunto", "búsqueda con llm"]
    },
    chats: {
      title: "Chats y lectura",
      summary: "La sección «Chats» reúne las conversaciones; a la derecha se abre una vista previa con mensajes, adjuntos, ramas e historial de ediciones.",
      steps: [
        "Abre «Chats» y elige una conversación de la lista u ordena la lista por título. Puedes filtrarla por origen, modelo y categoría.",
        "En la vista previa, desplázate por la conversación: la lista carga mensajes a medida que avanzas. Los botones de la cabecera van al principio o al final y cambian las opciones de visualización.",
        "Abre los ajustes de visualización de mensajes con el botón de engranaje: la fecha y la hora están activas por defecto y los campos técnicos se pueden mostrar por separado.",
        "Usa «Buscar en el chat» para buscar dentro de una conversación. Los marcadores ayudan a volver a un mensaje y el panel de ramas muestra respuestas alternativas si el origen las guardó.",
        "«Editar» crea una versión de trabajo: el original y el historial siguen disponibles. La posición de lectura se recuerda por separado para cada chat."
      ],
      note: "Puedes asignar una categoría de chat manualmente desde «Acciones»; la elección manual tiene prioridad sobre la sugerencia de un modelo.",
      keywords: ["chats", "conversación", "lectura", "vista previa", "marcadores", "ramas", "edición", "categoría"]
    },
    dates: {
      title: "Fechas de la lista de chats (0.8.2)",
      summary: "Desde la versión 0.8.2 la columna de fecha de «Chats» muestra el significado de fecha que elijas y no siempre la fecha de modificación en el archivo.",
      steps: [
        "Abre «Chats» y pulsa «Columnas y formatos» encima de la lista. En «Fecha en la lista de chats» elige una opción: «Último mensaje», «Creación de la conversación», «Añadido al Archivo» o «Modificado en el Archivo».",
        "«Último mensaje» es el nuevo modo predeterminado: es la fecha más reciente de un mensaje de usuario o asistente según la marca del origen. No se usan la hora de importación ni la de edición.",
        "«Creación de la conversación» toma la fecha de creación del origen. Si falta, se muestra la fecha del primer mensaje conocido con «≈» y una explicación en la ayuda contextual.",
        "«Añadido al Archivo» y «Modificado en el Archivo» son modos explícitos independientes. No sustituyen la fecha de la conversación ni se aplican automáticamente en lugar del último mensaje.",
        "La fecha y la hora de cada mensaje se activan por separado en los ajustes de visualización del chat. En la vista normal las fechas técnicas de importación permanecen ocultas."
      ],
      note: "Tras actualizar, la antigua combinación de «Modificado en el Archivo» para ordenar por fecha se cambia una vez a «Último mensaje». Un modo elegido explícitamente se conserva tras reiniciar.",
      keywords: ["fechas", "0.8.2", "último mensaje", "creación de la conversación", "añadido", "modificado", "≈", "chats"]
    },
    zoom: {
      title: "Zoom de texto",
      summary: "El zoom solo cambia el tamaño del texto en la zona de lectura y no agranda las listas, los paneles ni la cabecera del archivo.",
      steps: [
        "Abre una conversación o un documento de texto. En la cabecera de la vista previa busca el grupo compacto «− 100% +».",
        "Los botones «−» y «+» cambian el zoom en 10 puntos porcentuales, entre el 70% y el 200%. Pulsa el número para volver al 100% de inmediato.",
        "El zoom de chats y el de documentos se guardan por separado: cambiar el de un documento no mueve el de una conversación. Los valores se conservan entre elementos y tras reiniciar.",
        "Al cambiar el zoom de un chat, el primer mensaje legible permanece en su sitio. Las imágenes y los PDF usan sus propios botones de visualización."
      ],
      note: "El zoom de texto no sustituye al zoom de página del navegador ni a la escala DPI de Windows.",
      keywords: ["zoom", "tamaño de texto", "fuente", "70", "200", "100%", "documento", "chat"]
    },
    projects: {
      title: "Proyectos",
      summary: "Un proyecto reúne chats, adjuntos, registros de memoria y otros materiales relacionados en un mismo espacio de trabajo.",
      steps: [
        "Abre «Proyectos» y pulsa «Nuevo proyecto». Escribe un nombre y, si quieres, una descripción, y guarda.",
        "Elige un proyecto en la lista izquierda. «Añadir objetos» abre el selector de materiales del archivo; marca las filas necesarias y confirma.",
        "Para quitar un material, selecciónalo en la lista del proyecto y pulsa «Excluir del proyecto». El objeto sigue en el archivo; solo se elimina su vínculo con este proyecto.",
        "El campo de búsqueda y los filtros «Fuentes» y «LLM» ayudan a encontrar un proyecto. El filtro «Sin proyecto» muestra materiales que no pertenecen a ningún proyecto.",
        "Las sugerencias del modelo se abren con «Sugerencias». Aplicar un vínculo añade el objeto al proyecto, pero no sobrescribe el nombre, la descripción ni las exclusiones manuales."
      ],
      note: "Archivar un proyecto lo oculta de las listas de trabajo. El acceso de agentes externos al proyecto se activa aparte en «Ajustes» → «Conexiones y acceso».",
      keywords: ["proyectos", "proyecto", "vínculos", "añadir", "excluir", "sugerencias"]
    },
    library: {
      title: "Biblioteca",
      summary: "Una biblioteca es una colección temática de materiales. La biblioteca normal se llena a mano; la dinámica reúne objetos según reglas.",
      steps: [
        "Abre «Biblioteca» y pulsa «Nueva biblioteca». Elige el tipo «Normal» o «Dinámica», escribe un nombre y guarda.",
        "Añade materiales a una biblioteca normal con «Añadir materiales» o desde «Acciones» → «Añadir a la biblioteca». «Excluir de la biblioteca» saca un elemento.",
        "Para una biblioteca dinámica define reglas: tipos, nombre, extensión, origen, modelo, proyecto, tamaño y fechas. Los objetos que cumplen las reglas aparecen solos.",
        "Un material excluido a mano de una biblioteca dinámica no vuelve hasta que pulses «Devolver a la selección».",
        "A la izquierda aparecen las categorías por tipo y tus bibliotecas; «Sin vincular» muestra archivos sin vínculo con un chat."
      ],
      note: "Eliminar una biblioteca borra solo la colección y sus vínculos: los materiales siguen en el archivo. El acceso de agentes a la biblioteca se configura en «Conexiones y acceso».",
      keywords: ["biblioteca", "colección", "dinámica", "normal", "reglas", "exclusiones", "sin vincular"]
    },
    memory: {
      title: "Memoria",
      summary: "La sección «Memoria» guarda registros e instrucciones de larga duración procedentes de perfiles importados.",
      steps: [
        "Abre «Memoria» y elige un registro o filtra la lista por origen, modelo y categoría a la izquierda.",
        "En la vista del registro puedes asignar una categoría: «Sobre mí», «Preferencias», «Instrucciones para IA» o «Conocimiento y experiencia». La elección manual tiene prioridad sobre la automática.",
        "«Editar» crea una versión de trabajo del texto. El original, el historial de ediciones y los cambios entrantes siguen disponibles en la vista previa.",
        "«Contradicciones» inicia un análisis con el modelo elegido: busca posibles discrepancias y referencias a las fuentes originales. El propietario edita el texto del registro en disputa.",
        "Los registros y las instrucciones se pueden vincular a un proyecto o biblioteca desde «Acciones»; los vínculos no modifican el texto original."
      ],
      note: "Los registros y las instrucciones están cerrados a los modelos externos por defecto. El interruptor «Acceso para modelos» de la vista previa abre el acceso y aun así requiere los permisos de la conexión.",
      keywords: ["memoria", "registros", "instrucciones", "categoría", "contradicciones", "original", "edición"]
    },
    missing: {
      title: "Guiones y archivos ausentes",
      summary: "Un guion y un aviso de original ausente significan cosas distintas: el primero indica que el archivo no recibió el valor de un campo; el segundo, que la exportación no traía los bytes del archivo.",
      steps: [
        "Un guion «—» en una columna o propiedad significa que el archivo no recibió ese valor del origen: por ejemplo, una conversación no tiene fecha de creación, modelo, tamaño o proyecto guardados.",
        "No es un registro vacío ni un error de visualización. Si se desconoce la fecha de creación, «Chats» muestra «≈» según el primer mensaje conocido; nunca se inventa una fecha exacta.",
        "«Original no guardado» junto a un adjunto o «El original no está disponible» al abrirlo indican que la referencia existe, pero el archivo no tiene los bytes del archivo.",
        "Revisa la exportación: puede que no incluyera adjuntos o que no estuvieran disponibles en el origen. El archivo no descarga archivos del proveedor ni reconstruye bytes ausentes por el nombre.",
        "En «Ajustes» → «Almacenamiento», consulta «Vínculos sin archivo guardado» y pulsa «Comprobar archivos del archivo». Un archivo dañado o ausente se recupera de una copia de seguridad verificada."
      ],
      note: "Si la vista integrada no admite un archivo, descarga el original y ábrelo con una aplicación adecuada.",
      keywords: ["guion", "—", "ausente", "vínculo", "sin archivo", "original no guardado", "no disponible", "≈"]
    },
    archive: {
      title: "Archivo y borrado de elementos activos",
      summary: "La sección «Archivo» guarda los objetos retirados de las listas normales. Puedes restaurarlos o borrarlos de los registros activos conservando el original.",
      steps: [
        "Para sacar un material de las listas de trabajo, selecciónalo y elige «Mover al archivo». Confirma: el objeto desaparece de las secciones normales, pero se conservan su contenido y sus vínculos.",
        "En «Archivo», elige un objeto y pulsa «Restaurar» o «Devolver a la lista». En un chat, el acceso para modelos sigue desactivado tras restaurar hasta que lo permitas por separado.",
        "«Eliminar de activos» está disponible para chats, memoria y archivos. El registro permanece en el archivo con marca de borrado; volver a importarlo no lo devuelve a los activos.",
        "Para un objeto archivado, el propietario puede emitir un permiso de un solo uso: elige la conexión y la duración, pulsa «Emitir permiso» y entrega el identificador por separado de la clave. El permiso vale para una solicitud."
      ],
      note: "Los objetos archivados quedan ocultos para la búsqueda normal, los adjuntos y la lectura por agentes. Archivar un proyecto o una biblioteca también los oculta para el agente asignado.",
      keywords: ["archivo", "archivar", "restaurar", "eliminar de activos", "acceso de un solo uso", "permiso"]
    },
    journal: {
      title: "Diario y su anchura",
      summary: "El diario a la derecha de «Ajustes» muestra los problemas activos y el historial de eventos, importaciones, conflictos y acciones del propietario.",
      steps: [
        "Abre «Ajustes»: el diario está a la derecha. Arriba aparecen los problemas activos con su causa y una acción posible; debajo, el historial de eventos.",
        "El filtro «Todo / Importante / Crítico» cambia las entradas del historial. «Actualizar», «Copiar» y «Guardar en archivo» permiten compartir la información sin copiarla a mano.",
        "Arrastra el borde izquierdo del diario con el ratón o enfócalo y usa las teclas ← y →. La anchura se ajusta entre 280 y 2000 píxeles.",
        "El botón de plegar reduce el diario a una franja estrecha y restaura la anchura elegida al desplegarlo. En una ventana estrecha la anchura visible se limita temporalmente, pero el valor guardado no se pierde.",
        "El botón «Ir a la sección» de un evento abre el área de ajustes o tareas correspondiente. El diario no sustituye a una copia de seguridad."
      ],
      note: "La anchura del diario se guarda en los ajustes de la interfaz y se traslada con la carpeta de trabajo. Se admiten valores superiores al antiguo límite de 640 píxeles.",
      keywords: ["diario", "anchura", "historial", "problemas", "eventos", "filtro", "640", "2000", "280"]
    },
    conflicts: {
      title: "Conflictos de importación",
      summary: "Un conflicto aparece cuando el mismo objeto llega en una versión nueva, pero el archivo no puede elegir el texto con seguridad de forma automática.",
      steps: [
        "Abre «Ajustes» → «Importación y recolección» → «Exportaciones originales» o pulsa «Abrir conflictos» en el diario o en el resultado de una importación.",
        "Busca el registro en disputa y pulsa «Comparar». El archivo muestra la versión actual, la versión entrante del origen y, si está disponible, el original anterior.",
        "Si la conversación o el registro se editó a mano, lee las diferencias y elige «Mantener actual» o «Aceptar nueva». Puedes editar «Texto combinado» y pulsar «Guardar combinación».",
        "Si el origen no permite una identificación fiable, está disponible «Mantener en original»: el registro no se inserta automáticamente y el archivo queda en originales.",
        "Una decisión no se puede reabrir: los números de versión obsoletos se rechazan. Que falte un registro en un paquete nuevo nunca borra nada."
      ],
      note: "Una versión nueva se acepta automáticamente solo cuando su fecha es fiablemente más reciente y no hay ediciones manuales. Con una fecha igual o desconocida el archivo pide una decisión. También puedes seleccionar varios conflictos y aplicar una decisión a todos los registros seleccionados; el archivo pide confirmación antes de aplicarla y omite los borradores de combinación desactualizados con su propio estado.",
      keywords: ["conflicto", "comparar", "versión", "aceptar", "mantener", "combinar", "importación"]
    },
    backup: {
      title: "Copias de seguridad y restauración",
      summary: "Una copia contiene un volcado de la base de datos, los originales según el manifiesto, ajustes verificables y sumas de comprobación. Es opcional, pero protege frente a pérdida del disco y errores.",
      steps: [
        "Abre «Ajustes» → «Copias de seguridad». Activa «Crear copias de seguridad automáticamente», elige una carpeta en otro soporte físico y define el intervalo y la retención.",
        "Pulsa «Crear copia de seguridad» o «Guardar». El intervalo 0 activa solo el modo manual; una retención de 0 días conserva todo para siempre. Las copias antiguas sin composición conocida no se borran.",
        "Para SFTP pulsa «Copia de seguridad SFTP», guarda la clave de recuperación aparte de las copias e indica servidor, carpeta, usuario, contraseña y huella de la clave del servidor en formato SHA256:.",
        "Para restaurar pulsa «Restaurar copia», elige una copia local o cargada por SFTP y una carpeta nueva vacía. El archivo verifica el volcado y cada original y luego abre un almacenamiento separado.",
        "La restauración no sobrescribe el archivo actual y desactiva las conexiones y claves de modelos anteriores. Al abrirla, revisa adjuntos, permisos y programaciones."
      ],
      note: "Las claves API y los secretos DPAPI no entran en la copia. Para restaurar en otro equipo hará falta la clave de recuperación SFTP.",
      keywords: ["copia", "respaldo", "restaurar", "sftp", "programación", "retención"]
    },
    storage: {
      title: "Trasladar el almacenamiento",
      summary: "La carpeta de trabajo del archivo se puede llevar a otro disco local o extraíble. La carpeta anterior queda como punto de retorno.",
      steps: [
        "Abre «Ajustes» → «Almacenamiento» y pulsa «Cambiar ubicación». Elige una carpeta vacía e independiente en un disco local o extraíble.",
        "Pulsa «Validar ubicación»: el archivo calcula el espacio necesario con margen y después se habilita «Trasladar archivo».",
        "Confirma el traslado. El archivo termina las tareas activas, detiene PostgreSQL, copia el clúster, los archivos y los ajustes locales, verifica las sumas de comprobación y comprueba la base nueva.",
        "Al terminar la verificación se abre la carpeta nueva. Si el registro no se reanudó solo, inicia el archivo de nuevo con el mismo comando o acceso directo.",
        "Para volver al estado de la carpeta anterior, abre la misma ventana y pulsa «Volver a la carpeta anterior». Los datos nuevos quedan en la carpeta actual y se verán al cambiar de nuevo."
      ],
      note: "Si el disco de trabajo no está disponible, cierra la aplicación e iníciala con --storage-rollback; para una carpeta no estándar añade el --data anterior. Las carpetas de copias y SFTP no se sustituyen al trasladar.",
      keywords: ["traslado", "almacenamiento", "cambio", "retorno", "rollback", "disco", "carpeta"]
    },
    settings: {
      title: "Ajustes",
      summary: "Los ajustes se agrupan por categorías a la izquierda, el formulario elegido se abre en el centro y el diario de eventos queda a la derecha.",
      steps: [
        "«General»: idioma, pestaña inicial, inicio automático, abrir el archivo al iniciar, avisos de problemas, navegador del archivo y «Ejecutar asistente de configuración».",
        "«Apariencia»: tema, fuente de la interfaz, tamaño de fuente, densidad de listas, tamaño del texto de chats y documentos y fuente de código. Los cambios se aplican al momento.",
        "«Almacenamiento»: carpeta actual, volumen de datos, espacio libre, comprobación de originales, asistente de organización, reindexación de búsqueda y traslado.",
        "«Importación y recolección»: carpeta de registros de Codex e importación. «Copias de seguridad»: copias, programación y SFTP.",
        "«Modelos de lenguaje»: conexiones, permisos de datos y tareas, límites y prueba de conexión. «Conexiones y acceso»: agentes externos, extensión y red local.",
        "«Categorías de chats», «Tareas actuales» y «Acerca de»: renombrar categorías, cola y programaciones de LLM, versión, compilación, historial de cambios y búsqueda de actualizaciones en una carpeta."
      ],
      note: "Cada formulario guarda solo sus propios campos. Los cambios sin guardar de otra categoría permanecen en su formulario hasta cambiar de sección o cerrar la página.",
      keywords: ["ajustes", "general", "apariencia", "almacenamiento", "copias", "modelos", "categorías", "acerca de"]
    },
    access: {
      title: "Acceso y privacidad",
      summary: "Por defecto el archivo solo escucha en 127.0.0.1 y no envía materiales a modelos ni a la red. Los accesos se conceden por separado y se pueden revocar.",
      steps: [
        "En «Ajustes» → «Conexiones y acceso», abre «Conexiones». Crea una conexión distinta para cada agente o colector, elige su tipo, las colecciones permitidas y una colección de escritura.",
        "La clave de conexión se muestra una sola vez. Cópiala a los ajustes del cliente; el archivo solo guarda su hash. No des a un modelo claves de colector ni archivos personales.",
        "Para un agente, asigna proyectos y bibliotecas permitidos en su conexión. El acceso a un chat o material concreto se puede prohibir en «Acciones» o en la vista previa; el permiso de archivo se emite para una solicitud y un tiempo limitado.",
        "El interruptor «Acceso para modelos» en la vista de un chat, registro de memoria o instrucción prevalece sobre el permiso de la colección. Los perfiles y colectores no tienen rutas de lectura de historial; un agente no puede editar ni borrar registros.",
        "Para acceder desde otro dispositivo de la red local, activa «Acceso de agentes por red local», elige una IPv4 privada y un puerto HTTPS, reinicia el archivo y entrega al cliente la dirección, la huella del certificado y la clave. Tras restaurar una copia, las conexiones anteriores se desactivan."
      ],
      note: "Activar un LLM, enviar extractos y las operaciones de pago requieren una acción del propietario. El archivo no publica datos ni contacta con la nube sin tus ajustes.",
      keywords: ["acceso", "privacidad", "conexiones", "agente", "clave", "colecciones", "https", "red local", "permisos"]
    },
    llm: {
      title: "Modelos de lenguaje (LLM)",
      summary: "Los modelos son opcionales. El archivo funciona sin ellos y solo envía un extracto, aunque sea corto, después de elegir el modelo y confirmarlo.",
      steps: [
        "Abre «Ajustes» → «Modelos de lenguaje» y pulsa «Conectar modelo». Indica el nombre, el tipo de API, la dirección base, el identificador del modelo y la clave API.",
        "Marca las colecciones, orígenes y tipos de datos permitidos y luego las tareas: búsqueda, categorías de chats, clasificación de proyectos y memoria, análisis de memoria, análisis de imágenes o programaciones.",
        "Define el contexto, la respuesta máxima, los límites de tokens y los precios, y guarda. «Probar conexión» envía una solicitud de prueba y consume el límite de la conexión.",
        "En «Búsqueda», cambia a «Con LLM» y haz una pregunta. Antes de enviar, el archivo muestra el modelo, las colecciones, los datos y el volumen máximo; sin confirmación no se envía nada.",
        "Los trabajos y sugerencias están en «Ajustes» → «Tareas actuales», y también en «Proyectos», «Memoria» y el asistente de organización. Aplicar sugerencias nunca sobrescribe decisiones manuales."
      ],
      note: "Cambiar la conexión, los permisos o los límites exige una nueva confirmación. Si un trabajo falla o se detiene, queda en pausa y puede continuar desde la posición guardada.",
      keywords: ["llm", "modelo", "api", "clave", "límite", "tokens", "búsqueda con llm", "programación", "análisis"]
    },
    update: {
      title: "Actualización",
      summary: "La nueva versión se instala sobre el programa anterior con el mismo usuario de Windows. El archivo conserva los datos y el programa anterior para poder volver.",
      steps: [
        "Crea una copia de seguridad y sal del archivo desde el icono de la bandeja. Comprueba que el programa anterior no está abierto y que los discos del archivo y de la instalación anterior están disponibles.",
        "Ejecuta el instalador de la nueva versión con el mismo usuario de Windows y deja la carpeta del programa sin cambios. Revisa la carpeta de datos activos propuesta: si hay dudas, elige la carpeta existente del archivo.",
        "Libera espacio: orientativamente, al menos cuatro veces el tamaño de la carpeta de datos actual más 2 GiB en el disco de datos, y también espacio en TEMP y junto al programa. No apagues el equipo ni ejecutes el archivo en paralelo.",
        "Espera a que termine. El instalador copia y verifica los datos, aplica las migraciones a la copia, conserva la versión anterior y solo entonces cambia el inicio.",
        "Abre el archivo, revisa chats, adjuntos, ajustes y copias y crea una copia nueva. No apuntes el programa antiguo a la base actualizada."
      ],
      note: "Las comprobaciones de actualizaciones están en «Ajustes» → «Acerca de». El botón explícito comprueba la carpeta de instaladores elegida y la recuerda; la primera vez hay que elegirla. En el mismo panel puedes activar voluntariamente una programación local (1–720 horas): la comprobación programada solo compara la versión y anota el resultado en el diario, sin descargar ni instalar nada. El canal de red permanece desactivado hasta que se publique una fuente HTTPS de confianza y se configure la confianza en la firma; no hay descarga ni instalación automática desde la red. El instalador se ejecuta manualmente; si se interrumpe, vuelve a ejecutar el mismo instalador y no borres marcadores ni carpetas a mano.",
      keywords: ["actualización", "instalador", "versión", "migración", "retorno", "0.9.0", "programación", "diario", "red"]
    },
    diagnostics: {
      title: "Diagnóstico",
      summary: "El estado del archivo, el diario y la comprobación de archivos ayudan a entender qué ocurrió sin abrir la base de datos a mano.",
      steps: [
        "El icono «Ajustes» de la barra izquierda muestra el color del estado, y la barra inferior «Estado del archivo y de las operaciones» indica cuántas tareas y problemas hay activos.",
        "En «Ajustes» → «Acerca de», pulsa «Estado». Se abre una ventana con la versión, los problemas actuales y el registro de fallos de la sesión; el registro se puede copiar o guardar en un archivo.",
        "En «Ajustes» → «Almacenamiento», pulsa «Comprobar archivos del archivo» para verificar las sumas de comprobación de los originales. El resultado muestra cuántos archivos se comprobaron y cuántos faltan o están dañados.",
        "El diario a la derecha de «Ajustes» contiene eventos de importación, conflictos, cambios de estado y acciones del propietario. Busca un evento, lee la causa y la acción posible y pulsa «Ir a la sección».",
        "Si la base de datos o el servicio da un error, reinicia la aplicación desde la bandeja. Si el problema se repite, guarda el diario y el estado; no borres carpetas ni archivos de servicio a mano."
      ],
      note: "La comprobación de archivos y la restauración no sustituyen a una copia de seguridad. El diagnóstico no envía datos fuera del equipo.",
      keywords: ["diagnóstico", "estado", "diario", "comprobar archivos", "error", "sumas de comprobación", "versión"]
    }
  }
};
