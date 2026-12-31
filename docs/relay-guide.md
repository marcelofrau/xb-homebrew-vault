# Companion Relay Guide · Guia do Modo Relay · Guía del Modo Relay

> Jump to language: [English](#english) · [Português (Brasil)](#português-brasil) · [Español](#español)

---

<a id="english"></a>
## English

### What is Companion Relay Mode? (New in v3.0.0)

Starting with **XB Homebrew Vault v3.0.0** (Windows, macOS, Linux, and Android), connecting to your Xbox Developer Mode console automatically activates **Companion Relay Mode**.

When **XB Homebrew Vault (UWP)** is running on your Xbox, both apps discover each other automatically on your local Wi-Fi/Ethernet network and pair with zero configuration. Once paired, you can browse, install, update, uninstall, and launch homebrew directly from your couch with your Xbox controller — while XB Homebrew Vault on your PC or Android phone securely forwards the package deployment to Xbox Device Portal.

### Why is the Companion needed?

Xbox Developer Mode isolates UWP apps so packages installed from inside a UWP app are only registered for an internal background account (`UserMgr2`) and do not appear in Dev Home or launch properly. Only **Xbox Device Portal** registers apps for `DefaultAccount` so they appear in Dev Home and launch cleanly. Companion Relay Mode bridges this platform restriction cleanly and automatically without requiring credentials on the console.

### Quick 3-Step Pairing

1. **Connect on PC or Android:** Open **XB Homebrew Vault v3.0.0+** on Windows, macOS, Linux, or Android and connect to your Xbox in Developer Mode as usual.
   - A green **`Relay ready`** badge appears in the status bar (Desktop) or menu (Android).
2. **Open the Xbox app:** Launch **XB Homebrew Vault** on your Xbox (both devices on the same local network).
3. **Automatic pairing:** Within a few seconds, the top bar on your TV switches from **`Companion offline`** to **`Relay: <Your PC / Phone>`**, and Desktop/Android shows **`Relay paired`**.
    - **Install**, **Update**, **Uninstall**, **Install from URL**, and **Install from USB** unlock immediately!

### Leave the Relay available on desktop

In **Settings → Application**, enable **Start XBVault at sign-in**. This keeps **Autoconnect** enabled. XBVault starts quietly, waits for the configured Xbox, and restores the Relay after the console comes back online. Selecting **Disconnect** pauses reconnection until you connect manually again. Open the window from the tray (Windows/Linux), the menu bar (macOS), or by launching XBVault again. Use **Exit** to stop the Relay.

### Security

- **Local network only:** Traffic never leaves your LAN.
- **Per-session random token:** A fresh 128-bit token (`X-Relay-Token`) is generated on every connection.
- **Full Device Portal bridge (also ready for X-Files):** Forwards Device Portal APIs (packages, launch, User Folders / filesystem, SMB, system info) with streaming uploads and downloads over your local network while keeping your Device Portal password safely on your PC/phone. Open-proxy targets outside your Xbox are blocked.
- **Automatic teardown:** Disconnecting or closing XB Homebrew Vault stops the Relay immediately.

### Troubleshooting

- **Xbox stays on `Companion offline`:**
  - Verify both devices are on the same local network (not Guest Wi-Fi / client isolation).
  - On Windows, allow **XB Homebrew Vault** through Windows Defender Firewall for **Private networks** (TCP `8766`, UDP `8767`).
  - If you declined the Windows prompt, choose **Open Windows Firewall** from the XBVault tray menu. Check **Inbound Rules** for blocks on the XBVault executable. Windows shows the original prompt again only after the existing rules are removed, if notifications are enabled.
  - On Xbox, open **Settings → Install → Scan for Companion** to force an immediate LAN scan.

---

<a id="português-brasil"></a>
## Português (Brasil)

### O que é o Modo Relay? (Novo na v3.0.0)

A partir do **XB Homebrew Vault v3.0.0** (Windows, macOS, Linux e Android), ao conectar ao seu Xbox em Modo Desenvolvedor o **Modo Relay** é ativado automaticamente.

Quando o **XB Homebrew Vault (UWP)** estiver aberto no Xbox, os dois aplicativos se descobrem automaticamente na rede local e fazem o pareamento sem precisar configurar nada. Assim você instala, atualiza, desinstala e abre apps diretamente pelo controle na TV — enquanto o app do PC ou Android encaminha o deploy com segurança para o Xbox Device Portal.

### Por que o Companion é necessário?

O Modo Desenvolvedor do Xbox isola aplicativos UWP: pacotes instalados de dentro de um app UWP são registrados apenas em uma conta interna (`UserMgr2`), não aparecem na tela inicial do Dev Home e não abrem corretamente. Apenas o **Xbox Device Portal** registra apps na conta principal (`DefaultAccount`). O Modo Relay resolve essa limitação automaticamente sem precisar digitar credenciais no controle.

### Como parear em 3 passos

1. **Conecte no PC ou Android:** Abra o **XB Homebrew Vault v3.0.0+** no PC ou celular Android e conecte normalmente ao seu Xbox em Modo Desenvolvedor.
   - Um selo verde **`Relay pronto`** aparece na barra inferior (Desktop) ou no menu (Android).
2. **Abra o app no Xbox:** Inicie o **XB Homebrew Vault** no Xbox (na mesma rede Wi-Fi/cabo).
3. **Pareamento automático:** Em poucos segundos, o topo da TV muda de **`Companion offline`** para **`Relay: <Seu PC / Celular>`**, e o PC/Android mostra **`Relay pareado`**.
    - **Instalar**, **Atualizar**, **Desinstalar**, **Instalar por URL** e **Instalar via USB** ficam liberados na hora!

### Deixar o Relay disponível no desktop

Em **Configurações → Aplicativo**, ative **Iniciar o XBVault ao entrar no sistema**. Isso mantém a **Conexão automática** ativada. O XBVault inicia em segundo plano, espera pelo Xbox configurado e reativa o Relay quando o console volta à rede. Se você clicar em **Desconectar**, a busca fica pausada até uma nova conexão manual. Abra a janela pela bandeja (Windows/Linux), pela barra de menus (macOS) ou iniciando o XBVault novamente. Use **Sair** para encerrar o Relay.

### Segurança

- **Apenas na rede local (LAN):** Nenhum dado passa pela internet.
- **Token aleatório por sessão:** Um novo token de 128 bits (`X-Relay-Token`) é gerado a cada conexão.
- **Ponte completa do Device Portal (também pronta para o X-Files):** Encaminha as APIs do Device Portal (pacotes, abertura, User Folders / arquivos, SMB, informações do sistema) com streaming de upload e download na sua rede local, mantendo sua senha do Device Portal segura no PC/celular. Destinos externos fora do Xbox são bloqueados.
- **Desligamento automático:** Ao desconectar ou fechar o app, o Relay é encerrado imediatamente.

### Solução de problemas

- **O Xbox continua em `Companion offline`:**
  - Confira se ambos os dispositivos estão na mesma rede local (sem isolamento de rede Wi-Fi de visitantes).
  - No Windows, permita o **XB Homebrew Vault** no Firewall do Windows para redes **Privadas** (TCP `8766`, UDP `8767`).
  - Se você recusou a permissão, escolha **Abrir Firewall do Windows** no menu da bandeja do XBVault e verifique em **Regras de Entrada** se há bloqueios para o executável. O Windows só volta a mostrar o pop-up original depois que as regras existentes forem removidas, se as notificações estiverem habilitadas.
  - No Xbox, vá em **Ajustes → Instalar → Buscar Companion** para forçar uma nova varredura.

---

<a id="español"></a>
## Español

### ¿Qué es el Modo Relay? (Nuevo en v3.0.0)

Desde **XB Homebrew Vault v3.0.0** (Windows, macOS, Linux y Android), al conectarte a tu Xbox en Modo Desarrollador se activa automáticamente el **Modo Relay**.

Cuando abras **XB Homebrew Vault (UWP)** en tu Xbox, ambas aplicaciones se descubren automáticamente en la red local y se emparejan sin configuración manual. Podrás instalar, actualizar, desinstalar y abrir aplicaciones desde la TV con tu mando mientras la app en PC o Android reenvía de forma segura los paquetes al Xbox Device Portal.

### ¿Por qué es necesario el Companion?

El Modo Desarrollador de Xbox aísla las apps UWP: los paquetes instalados desde dentro de una app UWP solo se registran en una cuenta interna (`UserMgr2`), no aparecen en Dev Home y no pueden iniciarse. Solo **Xbox Device Portal** registra apps en `DefaultAccount`. El Modo Relay resuelve esta limitación automáticamente sin escribir contraseñas en la consola.

### Emparejamiento rápido en 3 pasos

1. **Conéctate en PC o Android:** Abre **XB Homebrew Vault v3.0.0+** y conéctate a tu Xbox en Modo Desarrollador como siempre.
   - Verás la insignia verde **`Relay listo`** en la barra inferior (Desktop) o en el menú (Android).
2. **Abre la app en Xbox:** Inicia **XB Homebrew Vault** en tu Xbox (en la misma red local).
3. **Emparejamiento automático:** En segundos la TV cambia de **`Companion offline`** a **`Relay: <Tu PC / Teléfono>`**, y PC/Android muestra **`Relay emparejado`**.
    - **Instalar**, **Actualizar**, **Desinstalar**, **Instalar desde URL** e **Instalar desde USB** se desbloquean al instante.

### Dejar el Relay disponible en escritorio

En **Configuración → Aplicación**, activa **Iniciar XBVault al iniciar sesión**. Esto mantiene activada la **Conexión automática**. XBVault se inicia en segundo plano, espera a la Xbox configurada y restablece el Relay cuando la consola vuelve a estar en línea. Si eliges **Desconectar**, se pausa la búsqueda hasta que te conectes manualmente de nuevo. Abre la ventana desde la bandeja (Windows/Linux), la barra de menús (macOS) o iniciando XBVault de nuevo. Usa **Salir** para detener el Relay.

### Seguridad

- **Solo red local (LAN):** El tráfico nunca sale de tu red doméstica.
- **Token aleatorio por sesión:** Se genera un nuevo token de 128 bits (`X-Relay-Token`) en cada conexión.
- **Puente completo del Device Portal (también listo para X-Files):** Reenvía las APIs del Device Portal (paquetes, lanzamiento, User Folders / archivos, SMB, información del sistema) con streaming de subida y bajada en tu red local, manteniendo tus credenciales en tu PC/teléfono. Se bloquean destinos externos fuera de tu Xbox.
- **Apagado automático:** Al desconectar o cerrar la app, el Relay se detiene inmediatamente.

### Firewall de Windows

Si rechazaste el aviso de Windows, elige **Abrir el Firewall de Windows** en el menú de la bandeja de XBVault y revisa las reglas de entrada para el ejecutable. Windows solo vuelve a mostrar el aviso original después de eliminar las reglas existentes, si las notificaciones están activadas.
