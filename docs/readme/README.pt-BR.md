# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | **Português (Brasil)** | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

O **CryptDrive** é um aplicativo para Windows 11 que **criptografa e envia arquivos diretamente para o Google Drive sem consumir armazenamento local** (**compatível com Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Arraste e solte ou copie/mova arquivos para o **explorador dedicado** — projetado com o visual e os recursos do Explorador de Arquivos do Windows — para enviar direto sem usar espaço local, ou use o **Explorador de Arquivos do Windows** integrado quando também quiser manter arquivos no PC acompanhando o status online (somente na nuvem ☁) / offline (salvo no PC ✓).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-pt-BR-dark.gif">
    <img src="../assets/gifs/hero-vault-pt-BR.gif" alt="Prévia do CryptDrive: explorador dedicado, envio criptografado direto por arrastar e soltar, integração ao Explorador de Arquivos do Windows e bloqueio em 1 clique" width="880">
  </picture>
</p>

Tanto os nomes dos arquivos quanto o conteúdo dentro do cofre são criptografados com AES-256 no seu PC antes do envio (o arquivo de chave protegido por senha `masterkey.cryptomator`, datas de modificação, tamanhos, quantidade de itens e o nome da própria pasta do cofre ficam sem criptografia no Google Drive).

- **Explorador dedicado com visual e recursos do Explorador de Arquivos do Windows — curva de aprendizado zero**: Use abas, barra de endereços, Painel de navegação, 7 modos de exibição, seleção em área, renomeação com `F2`, busca rápida `Ctrl+F` (índice de busca local criptografado) e temas Claro/Escuro com a mesma naturalidade do Explorador de Arquivos do Windows.
- **Arraste e solte ou copie/mova no explorador dedicado para criptografar e enviar direto ao Google Drive sem consumir espaço local**: Arraste e solte ou copie/cole (mover `Ctrl+X`→`Ctrl+V` / copiar `Ctrl+C`→`Ctrl+V`) do Explorador do Windows para o explorador dedicado para criptografar nomes e conteúdos na memória e enviar diretamente ao Google Drive — invisível para o Google (protegendo contra falsos positivos de varredura automática e banimentos de conta) e sem consumir armazenamento local para os arquivos mesmo em transferências enormes de HD/SSD externo (apenas pequenos dados de gerenciamento, como logs de operação, registros de sincronização e índice de busca, são salvos localmente). Mover e copiar dentro do cofre termina totalmente na nuvem (`0` bytes baixados).
- **Quando também quiser manter arquivos localmente, basta usar o Explorador de Arquivos do Windows (status online / offline (☁/✓) e ocultação em 1 clique)**: Integrado por cofre ao Explorador de Arquivos do Windows para você manter arquivos no PC sempre que precisar. Veja o status real online (somente na nuvem ☁) / offline (salvo no PC ✓) e use o botão direito **“Liberar espaço”** — recursos que Cryptomator + Google Drive para computador não conseguiam oferecer —, com desbloqueio automático diário e bloqueio com ocultação em 1 clique ao se afastar ou compartilhar a tela (o painel **“Atividade recente”** na área de notificação também exibe os nomes reais descriptografados).
- **Arquitetura de duplo modo de montagem por cofre (Unidade USB Virtual `D:`/`Z:` com 0 bytes no SSD + Modo Padrão sem drivers) e compatibilidade com Cryptomator**: O **modo Padrão** usa a Cloud Files API nativa do Windows 11 (`cldapi.dll`) sem drivers extras, sem Google Drive para computador e sem direitos de administrador. Instalando separadamente a biblioteca open-source **`Dokan` Library v2**, você ativa o **modo Unidade USB Virtual (`D:`–`Z:`)** fora de “Este Computador” com **0 bytes de consumo de arquivos no SSD local** (descriptografia em RAM de 32 KiB para vídeos, edição direta <= 16 MiB e upload em streaming de novas cópias > 16 MiB; para sobrescritas parciais > 16 MiB, salve primeiro no PC e depois copie). Disponível em **12 idiomas** na Microsoft Store e interoperável com **Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** (`SIV_CTRMAC` legado não suportado).

SO compatível: **Windows 11 (64 bits)** | Nuvem compatível: **Google Drive**.

> **Identificação do produto (aviso de não afiliação)**: O CryptDrive é um aplicativo independente para Windows criado pelo desenvolvedor independente `hinatamaxxx`. Não possui nenhuma afiliação com o “abylon CRYPTDRIVE” da abylonsoft, Google LLC (Google Drive) nem Skymatic GmbH (Cryptomator).

---

## Download (Microsoft Store)

A distribuição oficial é feita pela **Microsoft Store** (download gratuito + complemento de compra única no app): https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Download gratuito + compra única (pagamento único, sem assinatura)**: Baixe gratuitamente e clique em **“Testar demonstração”** no assistente inicial para abrir diretamente o cofre de demonstração online somente leitura, sem configurar chave OAuth nem fazer login no Google. Para usar seus próprios cofres, faça a verificação rápida da chave OAuth antes da compra e adquira o complemento permanente de pagamento único no app (sem mensalidades) para fazer login no Google, verificar leitura/gravação no Google Drive e usar seu próprio Google Drive (plano gratuito ou planos amplos como `Google AI Plus / Pro / Ultra`, etc.) como está, com todos os recursos desbloqueados e sem limite de cofres, arquivos ou espaço.
- **Sem privilégios de administrador e atualizações automáticas**: A versão da Microsoft Store instala sem permissão de administrador e recebe atualizações automaticamente. Uso pessoal, corporativo e comercial permitido.
- **Configuração única da Google Drive API apenas para seus próprios cofres**: Nenhuma configuração é necessária para testar o cofre de demonstração. Para seus próprios cofres, crie apenas na primeira vez uma chave OAuth gratuita para “App para computador” (JSON, ~5–10 min) no seu projeto do Google Cloud. Siga o [Guia de configuração da Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=pt-BR) ([Markdown em japonês](../google-api-setup-guide.md)) ou cole o prompt na extensão do Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).

---

## Demonstrações (GIFs)

### 1. Criptografe e envie arquivos direto ao Google Drive sem consumir armazenamento local

Os arquivos são criptografados na memória e enviados em streaming diretamente ao Google Drive sem criar cópias temporárias no armazenamento local. Mesmo transferências grandes de SSD/HD externo não lotam o disco C: (logs, estado de sincronização e índice de busca ficam salvos localmente).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-pt-BR-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-pt-BR.gif" alt="Arrastar e soltar arquivos no explorador dedicado para envio criptografado direto sem cópias temporárias no armazenamento local" width="840">
  </picture>
</p>

### 2. Integração ao Explorador de Arquivos do Windows e bloqueio/ocultação em 1 clique

Use o desbloqueio automático no dia a dia como unidade externa e bloqueie com 1 clique ao se afastar ou compartilhar a tela para ocultar o cofre imediatamente no Explorador de Arquivos.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-pt-BR-dark.gif">
    <img src="../assets/gifs/lock-and-tray-pt-BR.gif" alt="Integração ao Explorador de Arquivos do Windows e demonstração de bloqueio e ocultação em 1 clique" width="840">
  </picture>
</p>

### 3. Criptografia AES-256 local automática de nomes (`.c9r`) e conteúdo

Antes do envio, o CryptDrive criptografa automaticamente no seu PC os nomes dos arquivos (AES-SIV) e o conteúdo (AES-256-GCM em blocos de 32 KiB). Por ser compatível com o Cryptomator Vault Format 8, você também pode abrir o mesmo cofre no celular.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-pt-BR-dark.gif">
    <img src="../assets/gifs/cipher-transform-pt-BR.gif" alt="Como nomes e conteúdos são convertidos em texto cifrado .c9r localmente antes do envio ao Google Drive" width="840">
  </picture>
</p>

### 4. Alternância instantânea de tema Claro / Escuro (interface nativa em 12 idiomas)

Em **Geral → Aparência (tema)**, alterne com 1 clique entre os temas Claro e Escuro em todas as janelas abertas e no painel da área de notificação.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-pt-BR.gif" alt="Alternância com um clique entre modo claro e modo escuro nas configurações do aplicativo" width="840">
</p>

---

## Site oficial e documentação

- **Site oficial (visão geral, comparativo e FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=pt-BR
- **Guia de configuração da Google Drive API (~5–10 min, ilustrado)**: [Versão web](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=pt-BR) / [Markdown (japonês)](../google-api-setup-guide.md)
- **Guias práticos e artigos (8 artigos)**: [Índice de guias](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=pt-BR)
  - [Como montar o Google Drive criptografado como unidade USB virtual (D:/Z:) com 0 bytes no SSD no Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=pt-BR)
  - [Fluxo de cofre criptografado para liberar um SSD cheio de imagens de IA, vídeos e fotos](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=pt-BR)
  - [Como armazenar dados pessoais sensíveis e arquivos privados criptografados no Google Drive | Libere espaço local ocultando os nomes dos arquivos](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=pt-BR)
  - [Como ocultar pastas privadas ao compartilhar tela ou sair da mesa | Cofre com bloqueio em 1 clique](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=pt-BR)
  - [Como criptografar o Google Drive no Windows 11 | Guia prático de criptografia no lado do cliente](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=pt-BR)
  - [É possível colocar senha em uma pasta do Google Drive? Limites oficiais e soluções seguras](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=pt-BR)
  - [Como usar cofres do Cryptomator no Windows sem WinFsp ou app de sincronização | Windows Cloud Files API direta](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=pt-BR)
  - [Comparativo de softwares de criptografia para Google Drive no Windows | CryptDrive, Cryptomator, VeraCrypt e OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=pt-BR)
- **Suporte e solução de problemas**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=pt-BR
- **Formulário de contato e sugestões**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=pt-BR
- **Política de privacidade**: [Política de privacidade (web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=pt-BR) / [docs/privacy.html](../privacy.html)
- **Arquitetura técnica**: [docs/architecture.md](../architecture.md)
- **Guia de instalação para agentes de IA**: [AGENTS.md](../../AGENTS.md)

---

## Primeiros passos (4 etapas)

1. **Prepare sua chave de conexão do Google (JSON) (somente na 1ª vez, grátis, ~5–10 min)**
   Emita uma chave OAuth do tipo “App para computador” no seu projeto do Google Cloud. Siga o [Guia de configuração da Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=pt-BR) ([Markdown](../google-api-setup-guide.md)) ou cole o prompt na extensão [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).
2. **Conecte-se ao Google Drive**
   Abra o assistente em **“Abrir guia de conexão com o Google Drive…”** (ou em **“Conta”** nas Configurações), selecione o JSON baixado (ou clique em **“Inserir ID manualmente”** para informar ID e segredo do cliente) e clique em **“Registrar e verificar chave”** / **“Registrar e fazer login no Google”**. Ao fazer login, um modal guia em 3 etapas é exibido; quando o navegador (sincronizado com o idioma do CryptDrive) mostrar “O Google não verificou este app”, selecione **Avançado** → **Acessar (nome do app)** → **marque a permissão do Google Drive e clique em Continuar**. Você também pode adicionar outras contas em **“+ Adicionar Conta do Google…”** na mesma tela e permanecer logado em várias contas simultaneamente.
3. **Prepare um cofre**
   - **Criar novo cofre**: Clique em **“Criar novo cofre”** no canto superior direito e siga 3 etapas: (1) Nome → (2) Local (padrão `/My Drive/CryptDrive`) → (3) Senha (8+ caracteres). Anote com segurança a **chave de recuperação** exibida logo após a criação.
   - **Importar cofre existente no Google Drive**: Clique em **“Importar cofre existente”** → **“Procurar cofres no Google Drive”** para encontrar diretamente cofres Cryptomator já existentes.
   - **Migrar um cofre local do Cryptomator**: Use **“Migrar um cofre deste PC para o Google Drive”** para enviar os dados já criptografados (o cofre original não é apagado).
   - *Dica*: Recomendamos **criar um único cofre e organizar subpastas dentro dele como uma unidade D:** para gerenciar tudo com uma só senha.
4. **Desbloqueie e abra**
   Clique em **“Desbloquear”** no cartão do cofre, digite sua senha e clique em **“Abrir no CryptDrive”** para começar imediatamente.

---

## Interface do aplicativo

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/pt-BR/explorer-dark.webp">
        <img src="../assets/screenshots/pt-BR/explorer.webp" alt="Explorador dedicado">
      </picture>
      <br><strong>Explorador dedicado</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/pt-BR/vaults-dark.webp">
        <img src="../assets/screenshots/pt-BR/vaults.webp" alt="Lista de cofres e desbloqueio automático">
      </picture>
      <br><strong>Lista de cofres e desbloqueio automático</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/pt-BR/transfer-dark.webp">
        <img src="../assets/screenshots/pt-BR/transfer.webp" alt="Gráfico de velocidade e progresso">
      </picture>
      <br><strong>Gráfico de velocidade e progresso</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/pt-BR/activity-dark.webp">
        <img src="../assets/screenshots/pt-BR/activity.webp" alt="Atividade recente e espaço na área de notificação">
      </picture>
      <br><strong>Atividade recente e espaço na área de notificação</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/pt-BR/vault-dark.webp">
        <img src="../assets/screenshots/pt-BR/vault.webp" alt="Configurações do cofre e chave de recuperação">
      </picture>
      <br><strong>Configurações do cofre e chave de recuperação</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/pt-BR/general-dark.webp">
        <img src="../assets/screenshots/pt-BR/general.webp" alt="Tema visual e 12 idiomas de exibição">
      </picture>
      <br><strong>Tema visual e 12 idiomas de exibição</strong>
    </td>
  </tr>
</table>

### Janela de configurações (navegação esquerda)

- **Cofres**
  Organiza os cartões dos cofres registrados em seções recolhíveis por Conta do Google na ordem de cadastro. Com várias contas logadas ao mesmo tempo, você pode desbloquear e usar cofres de contas diferentes em paralelo sem trocar de conta. No topo há **“Bloquear todos os cofres”**, **“Importar cofre existente”** e **“Criar novo cofre”**. Cada cartão reúne status, pasta local, botões de ação (**“Desbloquear”** / **“Bloquear”**, **“Abrir no CryptDrive”**, **“Abrir no Explorador de Arquivos”**, **“Configurações”**) e o seletor **“Desbloquear automaticamente neste PC”**.
- **Conta**
  Suporta login simultâneo em múltiplas Contas do Google, exibindo e-mail, espaço livre e total de cofres de cada conta. Adicione contas por **“+ Adicionar Conta do Google…”** (com modal guia OAuth em 12 idiomas e 3 etapas), use o menu **“⋯”** no canto superior direito de cada cartão para **“Sair…”** (bloqueia primeiro apenas os cofres desbloqueados daquela conta) ou **“Remover conta…”** (remove cofres registrados, chaves de desbloqueio automático, índices de busca e pastas locais daquela conta sem alterar os dados criptografados no Google Drive), refaça login ou troque a chave JSON compartilhada da Google API.
- **Geral**
  Traz **“Aparência (tema)”** (Claro / Escuro / Automático, troca instantânea), idioma de exibição (12 idiomas: 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), início automático ao entrar no Windows, comportamento de clique no ícone da área de notificação, opção de confirmação ao excluir no Explorador do CryptDrive e atalho para o Gerenciador de Credenciais do Windows.
- **Atualizações**
  Verifica versão atual e estado de atualizações (a versão da Microsoft Store atualiza automaticamente).
- **Sobre**
  Visualize versão, compatibilidade, guia de configuração, termos de licença do CryptDrive e avisos de terceiros dentro do app.

### Ícone da área de notificação e painel “Atividade recente”

- **Comportamento padrão**: Clique esquerdo ou direito abre o painel vertical estilo OneDrive do Windows 11 na área de notificação; clique duplo esquerdo abre o Explorador do CryptDrive (personalizável em **“Geral”**).
- **Atividade recente**: Mostra transferências em andamento e histórico recente (envios, downloads, salvar no PC, mover, copiar, renomear, excluir e falhas) do mais recente para o mais antigo. O histórico fica apenas na memória e é limpo ao bloquear o cofre. Na parte inferior exibe o espaço livre de cada Conta do Google conectada.

---

## Uso no dia a dia

### Explorador do CryptDrive

Gerencie cofres com a experiência familiar do Explorador de Arquivos do Windows 11 (abas, barra de endereços, Painel de navegação, 7 modos de exibição, `F2` renomear, `Delete` excluir, seleção por arrasto [aditiva quando as caixas de seleção estão ativas], `Ctrl+N` nova janela, `Ctrl+F` busca, `Ctrl+L` para exibir o caminho local real e contraste claro/escuro Windows 11 Fluent 2).

- **Envios**: Arrastar e soltar, **“Adicionar arquivos…”**, **“Adicionar pasta…”** ou `Ctrl+V` do Explorador de Arquivos do Windows. Criptografa e transmite diretamente sem criar cópias temporárias no armazenamento local. A janela de transferência com gráfico de velocidade e barra suave a 60 fps permite pausar, retomar ou cancelar, e continua mesmo fechando o explorador. Durante a transferência, APIs nativas do Windows impedem suspensão automática, verificam espaço livre local e no Google Drive e alertam antes de desligar/reiniciar.
- **Mover e copiar no cofre**: Arrastar, `Ctrl+X` → `Ctrl+V` ou `Ctrl+C` → `Ctrl+V`. Executado na nuvem, sem baixar nem reenviar. Também é possível colar itens copiados no Explorador de Arquivos do Windows.
- **Abrir arquivos**: Abra vídeos, áudios e documentos nos apps padrão (arquivos somente online são baixados com indicador de progresso e edições são sincronizadas de volta).
- **Salvar no PC…**: Descriptografa e exporta arquivos ou pastas selecionados para qualquer pasta do PC (verifica antes o espaço livre e evita sobrescrever usando `Nome (2)`).
- **Exclusão e sincronização entre dispositivos**: A exclusão ocorre de forma não otimista após confirmação, movendo arquivos (e pastas com progresso item a item) para a Lixeira do Google Drive (recuperáveis em até 30 dias, exibidos com nome criptografado `.c9r`). Alterações de outros dispositivos são verificadas a cada minuto e edições simultâneas mantêm ambas as versões sem sobrescrever. Arquivos temporários como `desktop.ini`, `Thumbs.db`, `.DS_Store`, travas do Office (`~$*`, etc.), `*.tmp`, `*.crdownload` e `*.part` são excluídos automaticamente.

### Explorador de Arquivos nativo do Windows (Uso recomendado: Modo Padrão vs. Unidade USB Virtual)

Cofres desbloqueados podem ser usados diretamente no Explorador de Arquivos do Windows e desaparecem imediatamente ao bloquear. Como o modo de montagem é configurado **por cofre**, recomendamos escolher o ideal para cada tipo de arquivo:

- **Modo Padrão (Integração ao Explorador · padrão) = “Uso diário e arquivos editáveis”**: Ideal para documentos do dia a dia (Word / Excel / PowerPoint), notas, anotações em PDF, projetos em andamento, arquivos para acesso offline em viagens e PCs onde você prefere não instalar drivers extras (Dokan). Apenas os arquivos abertos ficam em cache local, garantindo velocidade de SSD ao reabrir e salvar e permitindo sobrescrever arquivos acima de 16 MiB sem restrições (clique com o botão direito em **“Sempre manter neste dispositivo”** ou **“Liberar espaço”** sempre que quiser alternar).
- **Modo Unidade USB Virtual (`D:`–`Z:`, com Dokan instalado à parte) = “Vídeos, e-books digitalizados e cofres de backup”**: Ideal para videotecas (filmes e gravações com avanço suave), e-books e mangás/quadrinhos digitalizados/escaneados (abrindo arquivos grandes PDF / ZIP / CBZ direto no leitor), acervos de imagens de IA generativa e fotos, além de backups raramente alterados. Descriptografa na RAM apenas os blocos de 32 KiB necessários, mantendo **0 bytes de consumo de arquivos no SSD local** mesmo ao abrir dezenas de GB, sem precisar usar “Liberar espaço” nem deixar caches descriptografados após bloquear.
- **Combinação recomendada e dica para envios em massa**: Separe dois cofres desbloqueados ao mesmo tempo — por exemplo, **“Dia a dia e Documentos” no Modo Padrão** e **“Vídeos, E-books Digitalizados e Backups” no Modo USB Virtual (`Z:`)** — para unir o melhor dos dois mundos (mover arquivos entre cofres diferentes exige descriptografar e recriptografar porque cada cofre tem sua própria chave mestra, então organize arquivos relacionados em pastas dentro do mesmo cofre). Além disso, **ao enviar centenas de arquivos em lote, arraste e solte (ou cole) diretamente no “Explorador do CryptDrive” acima em vez de copiar via `Z:` ou pasta integrada**: ele verifica as pastas de destino existentes em paralelo (até 6 por vez) sem gravação dupla no SSD e evita leituras de ícones do Explorador do Windows ou varreduras do Windows Defender durante o envio, entregando a transferência mais rápida e estável.

---

## Desbloqueio e segurança

- **Gestão e força da senha**: Sua senha nunca é salva nem enviada para fora do PC. Uma cópia local do arquivo de chave (`masterkey.cryptomator`) é protegida pelo Windows DPAPI para verificação rápida. Novos cofres exigem ao menos 8 caracteres, e recomendamos fortemente uma **frase-senha longa com várias palavras ou uma sequência aleatória de um gerenciador de senhas** contra ataques offline de força bruta.
- **Desbloquear automaticamente neste PC (ativado por padrão ao criar/desbloquear/importar)**: Quando ativado, salva a chave de desbloqueio (não a senha) no Gerenciador de Credenciais do Windows (protegido por DPAPI) como `CryptDrive: <Nome>` (como a opção **“Desbloquear automaticamente neste PC na próxima vez”** vem marcada por padrão nas caixas de criação, desbloqueio e importação, desmarque-a ou desligue a chave no cartão do cofre em PCs portáteis ou compartilhados; reativá-la no cartão do cofre sempre exige confirmar a senha).
- **Bloquear**: Bloqueia em 1 clique se não houver transferência ativa nem outro app usando arquivos (incluindo alças de leitura como reprodução de vídeo). Zera os bytes da chave na memória e oculta a entrada no Painel de navegação e os marcadores somente online (removendo a pasta local somente se não houver arquivos locais restantes). As chaves de desbloqueio automático permanecem no Gerenciador de Credenciais ao bloquear (para removê-las, desative **“Desbloquear automaticamente neste PC”** no cartão ou remova o cofre/conta). Arquivos abertos ou fixados permanecem descriptografados em `%USERPROFILE%\CryptDrive` após o bloqueio — libere-os com clique direito **“Liberar espaço”** ou bloqueie o Windows com `Win+L` ao sair.
- **Modelo de ameaças, limites e base de segurança verificável em 4 camadas (detalhes em [SECURITY.md](../../SECURITY.md))**: Como `masterkey.cryptomator` fica no Google Drive, a confidencialidade depende da força da senha (não há suporte a chave física ou passkey). Datas de modificação, tamanhos, contagens e o nome da pasta do cofre não são criptografados, e exclusão, reversão ou troca de texto cifrado por um invasor com acesso de escrita ao Google Drive não pode ser detectada. O escopo OAuth é acesso completo ao Drive (`drive`). Embora não tenha sido realizada auditoria manual paga de código ou criptografia por terceiros, a transparência e a segurança são garantidas por 4 camadas verificáveis: ① **Revisão oficial da Microsoft Store e distribuição exclusiva via MSIX assinado pela Microsoft** (sem `.exe` avulso fora da Store), ② **Código-fonte completo público no GitHub e relato privado de vulnerabilidades em [SECURITY.md](../../SECURITY.md)**, ③ **GitHub Secret Scanning (Push Protection) e monitoramento contínuo de vulnerabilidades com Dependabot**, e ④ **Zero servidores do desenvolvedor** (comunicação HTTPS direta PC ⇄ API oficial do Google e verificação automatizada com vetores de teste RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8).
- **Chave de recuperação (`XXXX-XXXX-…`)**: Permite desbloquear e redefinir a senha em caso de esquecimento. Veja-a a qualquer momento em **“Configurações”** → **“Exibir chave de recuperação…”** (exige confirmar senha); ao copiar, ela não vai para o histórico nem para a sincronização da área de transferência do Windows.
- **Alteração de senha e `.bkup`**: Reescreve apenas o arquivo de chave, concluindo instantaneamente. Seguindo o padrão Cryptomator, mantém o backup anterior (`masterkey.cryptomator.XXXXXXXX.bkup`). Se suspeitar de vazamento da senha, crie um novo cofre e migre os dados em vez de apenas trocar a senha.
- **Remover ou excluir cofre (confirmação em 2 etapas)**: **“Remover da lista…”** remove a entrada, a chave de desbloqueio automático, a exibição no Explorador e a pasta local neste PC (incluindo arquivos offline), preservando o cofre no Google Drive. **“Excluir cofre…”** (botão vermelho) exige confirmar a senha e digitar `delete my data` para mover o cofre à Lixeira do Google Drive e limpar os arquivos locais.

---

## Migração e uso conjunto com o Cryptomator

O CryptDrive lê e grava Vault Format 8 (`SIV_GCM`) diretamente sem conversão, portanto **não é uma migração de mão única**. Você pode usar o mesmo cofre com o CryptDrive no Windows e com o Cryptomator no macOS, Linux e smartphones.

| Item | Especificação compatível com Cryptomator |
| --- | --- |
| Nomes de arquivo | Criptografia AES-SIV (`.c9r`); nomes com mais de 220 caracteres são divididos em pastas `.c9s` |
| Conteúdo dos arquivos | AES-256-GCM (blocos de 32 KiB) |
| Estrutura de pastas | `dir.c9r` com backup `dirid.c9r` |
| Arquivo de chave mestra | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap); troca de senha em qualquer app permanece compatível |
| Backups de chave | `masterkey.cryptomator.XXXXXXXX.bkup` (4 primeiros bytes de SHA-256); backups existentes são preservados |
| Chave de recuperação | **Formato visual diferente** (Cryptomator usa 44 palavras em inglês; CryptDrive usa código alfanumérico `XXXX-XXXX-…`). Ambos representam a mesma chave subjacente, mantendo válidas no Cryptomator as chaves de 44 palavras |

As primitivas criptográficas (scrypt, AES-SIV, RFC 3394 etc.) são verificadas em testes automatizados contra vetores de teste públicos da RFC. Veja [docs/architecture.md](../architecture.md).

---

## Limites do Google Drive

Especificações de novembro de 2026. Consulte os [Limites de uso da Google Drive API](https://developers.google.com/workspace/drive/api/guides/limits) para valores atualizados.

| Limite | Valor | Impacto no CryptDrive |
| --- | --- | --- |
| Cota de envio | Até 750 GB por dia por conta | Migrações grandes se dividem em vários dias (é possível retomar após ~24 horas) |
| Capacidade | Armazenamento da Conta do Google (compartilhado com Gmail e Fotos) | O espaço livre aparece em **“Conta”** e no painel da área de notificação |
| Tamanho máximo por arquivo | Até 5 TB por arquivo | Sem limite prático |
| Limite de usuários (app não verificado) | Até 100 usuários no total | Suficiente para uso pessoal, familiar ou em pequenos grupos |
| Expiração do login | 7 dias se o status de publicação for “Teste” | Siga o guia e altere para **“Em produção”** para evitar novo login |
| Custo da API | Gratuita para uso normal | Sem cobranças se não vincular conta de faturamento |

---

## Privacidade, desinstalação e solução de problemas

### Privacidade

Na integração atual com o Google Drive, o CryptDrive não usa servidores do desenvolvedor; os dados do cofre trafegam diretamente por HTTPS entre seu PC e a Google Drive API (separadamente, envia solicitações somente leitura `GET`/`HEAD` sem dados de usuário ao GitHub Pages para a página de conclusão de login, verificação do guia, texto de prompts `ai-prompts.json` e arquivos do cofre de demonstração pré-compra. Na versão Microsoft Store, compra e licença usam apenas a Microsoft Store e a API nativa `Windows.Services.Store`, sem servidor do desenvolvedor). Tokens OAuth e cópias de chaves são protegidos pelo Windows DPAPI, índices de busca locais com AES-256-GCM e nenhuma telemetria ou análise é enviada. *(Nota: Se futuras atualizações incluírem integrações como OneDrive, os mecanismos de autenticação ou rede podem mudar e serão informados nas notas de atualização e na Política de Privacidade.)* Veja a [Política de privacidade](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=pt-BR) ([docs/privacy.html](../privacy.html)).

### Desinstalação

Desinstale em **Configurações → Aplicativos → Aplicativos instalados** do Windows. Seus cofres criptografados no Google Drive permanecem intactos.

Na versão da Microsoft Store, **chaves de desbloqueio automático no Gerenciador de Credenciais** e **arquivos descriptografados em `%USERPROFILE%\CryptDrive`** permanecem após a desinstalação. Caso não precise mais deles, desative **“Desbloquear automaticamente neste PC”** em cada cartão antes de desinstalar (ou use **“⋯” → “Remover conta…”** em **“Conta”** para remover juntas as chaves e pastas locais da conta), ou apague manualmente as entradas `CryptDrive:` no Gerenciador de Credenciais do Windows e `%USERPROFILE%\CryptDrive`.

### Solução de problemas

| Sintoma | Causa comum e solução |
| --- | --- |
| `redirect_uri_mismatch` | O tipo de cliente OAuth não é **“App para computador”** |
| `access_denied` / app bloqueado | O status continua em “Teste” — clique em **“Publicar aplicativo”** em Público-alvo |
| Login expira após ~7 dias | O status de publicação continua em “Teste” |
| Acesso ao Google Drive não concedido | A caixa de permissão do Google Drive foi desmarcada na tela de consentimento |
| Limite diário de envio atingido | Cota de 750 GB/dia do Google Drive — tente novamente após ~24 horas |
| Aviso “Pasta/Arquivo em uso” ao sobrescrever na Unidade USB Virtual | Sobrescrever em uma pasta aberta no Explorador de Arquivos (especialmente com instaladores grandes `.exe` / `.msi`) pode coincidir com a verificação do Windows Defender ou a leitura de ícones. Aguarde alguns segundos (ou dezenas de segundos em arquivos grandes) e clique em **Tentar novamente**, ou feche a pasta de destino antes de copiar |

Na versão da Microsoft Store, os logs diários ficam em `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`.

---

## Histórico de versões

*Lançado após a fase de protótipos e reescrita completa v0.7–v0.18 (2026/10–11), eliminando todas as ferramentas externas em favor de um motor de criptografia em C# puro e integração nativa ao Windows 11.*

- **v1.1.7** (2026/12/21): Unificação e simplificação do gerenciamento interno de estado entre o modo Padrão e o modo Unidade USB Virtual, melhorando a precisão na detecção de alterações em sincronizações paralelas; reforço na proteção de exclusão de links simbólicos e junções externas no modo Padrão, remoção prioritária de arquivos temporários de visualização e responsividade ao encerrar o app ou desligar o Windows, além da limpeza de chaves na memória ao encerrar a ponte.
- **v1.1.6** (2026/12/20): Reforço na limpeza de memória (zeramento) durante gravações em streaming de arquivos grandes em Unidades USB Virtuais e no processamento de nomes de arquivos criptografados; melhoria na recuperação de falhas parciais ao expandir pastas no modo Padrão, na verificação criptográfica de cabeçalhos ao sincronizar arquivos vazios e na proteção ao excluir nomes longos (.c9s) e pastas com nomes especiais.
- **v1.1.5** (2026/12/20): Reenvio automático e preservação como cópia de conflito em quedas temporárias de conexão ou conflitos ao salvar em Unidades USB Virtuais, montagem protegida contra gravação para pastas compartilhadas somente leitura e proteção de arquivos movidos durante a exclusão de pastas; pré-leitura mais estável na reprodução de vídeo, sincronização de alterações mais ágil em cofres com muitas pastas e melhor controle de novas tentativas em caso de erro.
- **v1.1.4** (2026/12/19): Verificação de atualizações da Microsoft Store no app e “Atualizar e reiniciar” seguro (protege transferências ativas e arquivos abertos, detecta atualizações externas da Store e reinicia com segurança); notas de desinstalação ampliadas na Política de Privacidade.
- **v1.1.3** (2026/12/19): Melhor compatibilidade com nomes NFD do Cryptomator no macOS / iOS, datas anteriores a 1601 e recuperação automática de arquivos de estado locais corrompidos.
- **v1.1.2** (2026/12/19): Atalhos do Menu Iniciar alinhados 1:1: “CryptDrive” abre Configurações e “CryptDrive Explorer” abre o explorador integrado.
- **v1.1.1** (2026/12/19): Restauração online aprimorada de licenças da Microsoft Store logo após instalar em outro PC ou usar “Restaurar compra”.
- **v1.1.0** (2026/12/18): Modo Unidade USB Virtual (Dokan, D:–Z:) com 0 bytes no SSD local; botão limpar busca (×), detecção automática de cofres excluídos/na lixeira, retorno ao primeiro plano após login no navegador e layout de Configurações 16:9.
- **v1.0.3** (2026/12/14): Lançamento inicial na Microsoft Store (12 idiomas, Cofre Demo somente leitura sem configuração, verificação OAuth pré-compra e prompt gratuito de configuração com IA).

---

## Desenvolvedores e licença

### Compilar a partir do código-fonte (requer .NET 10 SDK)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Pacote MSIX e ativos visuais da Microsoft Store
```

Para configurar com um agente de IA, consulte [AGENTS.md](../../AGENTS.md).

### Licença

O código-fonte é público. Qualquer pessoa pode visualizá-lo e auditá-lo, e **você pode compilar o CryptDrive a partir do código-fonte para uso próprio, pessoal ou comercial** ([LICENSE.txt](../../LICENSE.txt)). A versão da Microsoft Store também é permitida para uso pessoal e empresarial.

Contudo, é proibido distribuir, publicar, compartilhar ou vender executáveis compilados, instaladores, pacotes ou versões modificadas a terceiros. Compilações próprias não recebem atualizações automáticas; para uso imediato com atualização automática, obtenha o CryptDrive na Microsoft Store.

O CryptDrive é fornecido **“NO ESTADO EM QUE SE ENCONTRA” (“AS IS”)** sem garantias de qualquer tipo; contudo, esta limitação não se aplica a danos causados por dolo ou negligência grave do titular dos direitos autorais, nem nos casos em que a isenção ou limitação de responsabilidade não seja permitida pela Lei de Contratos de Consumo do Japão ou por outras leis obrigatórias de proteção ao consumidor aplicáveis. Quando o titular dos direitos autorais for responsável por negligência leve nos termos da Lei de Contratos de Consumo do Japão ou de outras leis aplicáveis, a responsabilidade fica limitada ao valor efetivamente pago pelo usuário pela licença do software. Você é o único responsável por manter backups independentes dos arquivos importantes em outras mídias (consulte [LICENSE.txt](../../LICENSE.txt) e a [Política de privacidade](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=pt-BR)).

Os componentes de terceiros utilizados internamente (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) seguem suas respectivas licenças MIT ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt); os binários nativos de tempo de execução do Windows do pacote autônomo seguem as licenças de redistribuição Microsoft .NET Library / Windows SDK; a biblioteca opcional `Dokan` Library v2 [`dokan2.dll` / `dokan2.sys`] para o modo de unidade USB virtual não é empacotada e é instalada separadamente pelos usuários que optarem por utilizá-la). O motor de criptografia, o cliente Google Drive API v3 e o Explorador do CryptDrive (`src/CryptDrive/Explorer`) são implementados em C# com base em especificações públicas, no tema WPF Fluent do .NET 10 (MIT) e nas APIs públicas do Windows (veja [docs/architecture.md](../architecture.md)).
