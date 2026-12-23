export default {
  groups: [
    { title: "Primeiros passos", ids: ["start", "import", "update"] },
    { title: "Busca e leitura", ids: ["search", "chats", "dates", "zoom", "missing"] },
    { title: "Organização dos materiais", ids: ["projects", "library", "memory", "archive"] },
    { title: "Confiabilidade e mudança", ids: ["journal", "conflicts", "backup", "storage", "diagnostics"] },
    { title: "Configurações e acesso", ids: ["settings", "access", "llm"] }
  ],
  topics: {
    start: {
      title: "Instalação e primeira execução",
      summary: "O arquivo funciona neste computador e guarda conversas, anexos e configurações em uma pasta local. Para o uso diário não precisa de modelos nem de conexão de rede.",
      steps: [
        "Execute o instalador do Alexish Archive com a sua conta do Windows, escolha o idioma e a pasta do programa. Não são necessários privilégios de administrador para instalar no seu perfil.",
        "Siga o assistente de configuração: escolha um tema e uma pasta de dados separada e, se quiser, ative a importação automática, as cópias de segurança e os modelos. As etapas opcionais podem ser puladas com «Configurar mais tarde».",
        "Depois de escolher o navegador, a seção «Busca» será aberta. Você pode chamar o assistente novamente em «Configurações» → «Geral» pelo botão «Iniciar assistente de configuração».",
        "Fechar a aba não interrompe o arquivo: ele continua funcionando na bandeja do sistema. Para sair de vez, use o ícone da bandeja; ao sair, o serviço e o PostgreSQL são encerrados.",
        "O botão ⓘ ao lado do título de uma seção ou a tecla F1 abre as instruções da seção atual. O botão «Voltar para» leva de volta ao mesmo lugar e preserva filtros, seleção e rolagem."
      ],
      note: "A instalação requer um disco local do Windows com permissões de arquivo. Pastas de rede e links simbólicos não são compatíveis.",
      keywords: ["instalação", "primeira execução", "assistente", "bandeja", "F1", "ajuda", "instalar"]
    },
    import: {
      title: "Importar exportações",
      summary: "O arquivo aceita exportações oficiais do ChatGPT, Claude, DeepSeek, Gemini e Grok, além do próprio formato Archive. A importação acontece localmente.",
      steps: [
        "Abra «Configurações» → «Importação e coleta» e clique em «Importar exportação». Escolha a origem e o arquivo: ChatGPT e Claude aceitam ZIP ou JSON, DeepSeek exige um ZIP da versão 3, Gemini exige um Google Takeout com o histórico de atividades em HTML em russo e Grok exige um ZIP do xAI.",
        "Informe um nome permanente para a conta. Use nomes diferentes para contas diferentes e mantenha o nome anterior ao importar de novo a mesma conta.",
        "Para monitorar pastas automaticamente, clique em «Importação automática» na mesma seção, adicione pastas locais, informe se necessário a conta de cada pasta, escolha o que fazer com o arquivo original e clique em «Salvar configurações».",
        "Ative «Ativar importação automática» e, se quiser, as notificações, depois clique em «Verificar downloads». «Parar verificação» interrompe a varredura atual e «Pausar importação automática» impede novas tarefas automáticas.",
        "Acompanhe o andamento em «Fila e histórico», os originais em «Originais» e as atualizações em disputa em «Conflitos»."
      ],
      note: "A pasta «Downloads» é somente leitura para o arquivo: não é possível mover arquivos dela nem salvar arquivos nela. Em ZIPs mistos do Gemini e do xAI, só a parte permitida é guardada.",
      keywords: ["importar", "exportação", "importação automática", "downloads", "chatgpt", "claude", "deepseek", "gemini", "grok", "archive"]
    },
    search: {
      title: "Conversas e busca",
      summary: "A busca geral encontra conversas, mensagens, anexos, memória, projetos, bibliotecas e eventos técnicos dentro dos registros disponíveis.",
      steps: [
        "Em «Busca», digite palavras ou uma frase. O modo «Palavras e frases» usa o índice de texto completo do PostgreSQL; «Texto exato / código» procura uma ocorrência literal, incluindo sinais e trechos de código.",
        "Abra «Filtros» à esquerda e, se precisar, limite tipo, formato, nome, tamanho, datas, modelo, origem, projeto ou exibição do arquivo. As condições são aplicadas na hora.",
        "Clique em «Buscar» ou pressione Enter. A quantidade de resultados e o andamento aparecem acima da lista; «Cancelar busca» interrompe uma consulta longa.",
        "Selecione uma linha para abrir o material em «Visualização». Para um trecho encontrado, use o realce e o botão «Abrir conversa» ou «Abrir na visualização».",
        "Guarde uma combinação útil de condições com «Salvar conjunto»; até 20 conjuntos ficam disponíveis na lista «Conjunto de busca». «Limpar filtros» apaga as condições."
      ],
      note: "A seção «Conversas» tem filtros por origem, modelo e categoria. Em «Busca» existe ainda o modo «Com LLM»: ele envia a pergunta e os trechos somente ao modelo escolhido e só depois de você confirmar.",
      keywords: ["busca", "conversas", "filtros", "encontrar", "fts", "exato", "conjunto", "busca com llm"]
    },
    chats: {
      title: "Conversas e leitura",
      summary: "A seção «Conversas» reúne as conversas; à direita abre-se a visualização com mensagens, anexos, ramificações e histórico de edições.",
      steps: [
        "Abra «Conversas» e escolha uma conversa na lista ou ordene a lista por título. Você pode filtrá-la por origem, modelo e categoria.",
        "Na visualização, role a conversa: a lista carrega as mensagens conforme você desce. Os botões do cabeçalho vão ao início ou ao fim e alteram as opções de exibição.",
        "Abra as configurações de exibição das mensagens pelo botão de engrenagem: data e hora ficam ativas por padrão, e os campos técnicos podem ser mostrados separadamente.",
        "Use «Buscar na conversa» para procurar dentro de uma conversa. Os favoritos ajudam a voltar a uma mensagem, e o painel de ramificações mostra respostas alternativas quando a origem as guardou.",
        "«Editar» cria uma versão de trabalho: o original e o histórico continuam disponíveis. A posição de leitura é lembrada separadamente para cada conversa."
      ],
      note: "Você pode atribuir uma categoria à conversa manualmente em «Ações»; a escolha manual tem prioridade sobre a sugestão do modelo.",
      keywords: ["conversas", "conversa", "leitura", "visualização", "favoritos", "ramificações", "edição", "categoria"]
    },
    dates: {
      title: "Datas na lista de conversas (0.8.2)",
      summary: "A partir da versão 0.8.2 a coluna de data em «Conversas» mostra o significado de data escolhido, em vez de sempre mostrar a data de alteração no arquivo.",
      steps: [
        "Abra «Conversas» e clique em «Colunas e formatos» acima da lista. Em «Data na lista de conversas», escolha «Última mensagem», «Criação da conversa», «Adicionado ao Arquivo» ou «Alterado no Arquivo».",
        "«Última mensagem» é o novo padrão: é a data mais recente de uma mensagem do usuário ou do assistente pela marcação da origem. Hora de importação e de edição não entram.",
        "«Criação da conversa» usa a data de criação da origem. Se ela não existir, aparece a data da primeira mensagem conhecida com «≈» e uma explicação na dica.",
        "«Adicionado ao Arquivo» e «Alterado no Arquivo» são modos explícitos e separados. Eles não substituem a data da conversa nem são aplicados automaticamente no lugar da última mensagem.",
        "A data e a hora de cada mensagem são ativadas separadamente nas configurações de exibição da conversa. Na visualização normal, datas técnicas como a de importação ficam ocultas."
      ],
      note: "Após a atualização, a antiga combinação «Alterado no Arquivo» para ordenar por data é trocada uma única vez por «Última mensagem». Um modo escolhido explicitamente permanece após reiniciar.",
      keywords: ["datas", "0.8.2", "última mensagem", "criação da conversa", "adicionado", "alterado", "≈", "conversas"]
    },
    zoom: {
      title: "Zoom do texto",
      summary: "O zoom altera apenas o tamanho do texto na área de leitura e não amplia listas, painéis ou o cabeçalho do arquivo.",
      steps: [
        "Abra uma conversa ou um documento de texto. No cabeçalho da visualização, encontre o grupo compacto «− 100% +».",
        "Os botões «−» e «+» mudam o zoom em 10 pontos percentuais, entre 70% e 200%. Clique no número para voltar a 100% na hora.",
        "O zoom de conversas e o de documentos são guardados separadamente: mudar o zoom de um documento não desloca o da conversa. Os valores são mantidos entre itens e após reiniciar.",
        "Ao mudar o zoom da conversa, a primeira mensagem legível permanece no lugar. Imagens e PDFs usam os próprios botões de visualização."
      ],
      note: "O zoom do texto não substitui o zoom de página do navegador nem a escala DPI do Windows.",
      keywords: ["zoom", "tamanho do texto", "fonte", "70", "200", "100%", "documento", "conversa"]
    },
    projects: {
      title: "Projetos",
      summary: "Um projeto reúne conversas, anexos, registros de memória e outros materiais relacionados em um mesmo espaço de trabalho.",
      steps: [
        "Abra «Projetos» e clique em «Novo projeto». Informe um nome e, se quiser, uma descrição, e salve.",
        "Escolha um projeto na lista à esquerda. «Adicionar objetos» abre a seleção de materiais do arquivo; marque as linhas necessárias e confirme.",
        "Para retirar um material, selecione-o na lista do projeto e clique em «Excluir do projeto». O objeto continua no arquivo; apenas o vínculo com este projeto é removido.",
        "O campo de busca e os filtros «Origens» e «LLM» ajudam a achar um projeto. O filtro «Sem projeto» mostra materiais que não pertencem a nenhum projeto.",
        "As sugestões do modelo abrem em «Sugestões». Aplicar um vínculo adiciona o objeto ao projeto sem sobrescrever nome, descrição ou exclusões manuais."
      ],
      note: "Arquivar um projeto o oculta das listas de trabalho. O acesso de agentes externos ao projeto é ativado à parte em «Configurações» → «Conexões e acesso».",
      keywords: ["projetos", "projeto", "vínculos", "adicionar", "excluir", "sugestões"]
    },
    library: {
      title: "Biblioteca",
      summary: "Uma biblioteca é uma seleção temática de materiais. A biblioteca comum é preenchida à mão; a dinâmica reúne objetos por regras.",
      steps: [
        "Abra «Biblioteca» e clique em «Nova biblioteca». Escolha o tipo «Comum» ou «Dinâmica», dê um nome e salve.",
        "Adicione materiais à biblioteca comum com «Adicionar materiais» ou por «Ações» → «Adicionar à biblioteca». «Excluir da biblioteca» tira um item.",
        "Para uma biblioteca dinâmica, defina regras: tipos, nome, extensão, origem, modelo, projeto, tamanho e datas. Os objetos correspondentes aparecem sozinhos.",
        "Um material excluído manualmente de uma biblioteca dinâmica não volta até você remover a exclusão em «Devolver à seleção».",
        "À esquerda ficam as categorias por tipo e as suas bibliotecas; «Sem vínculo» mostra arquivos sem ligação com uma conversa."
      ],
      note: "Excluir uma biblioteca remove apenas a seleção e os seus vínculos: os materiais continuam no arquivo. O acesso de agentes à biblioteca é configurado em «Conexões e acesso».",
      keywords: ["biblioteca", "seleção", "dinâmica", "comum", "regras", "exclusões", "sem vínculo"]
    },
    memory: {
      title: "Memória",
      summary: "A seção «Memória» guarda registros e instruções de longa duração vindos de perfis importados.",
      steps: [
        "Abra «Memória» e escolha um registro ou filtre a lista por origem, modelo e categoria à esquerda.",
        "Na visualização do registro você pode atribuir uma categoria: «Sobre mim», «Preferências», «Instruções para IA» ou «Conhecimento e experiência». A escolha manual tem prioridade sobre a automática.",
        "«Editar» cria uma versão de trabalho do texto. O original, o histórico de edições e as mudanças recebidas continuam disponíveis na visualização.",
        "«Contradições» inicia uma análise com o modelo escolhido: ele procura possíveis divergências e referências às fontes originais. O dono edita o texto do registro em disputa.",
        "Registros e instruções podem ser vinculados a um projeto ou biblioteca por «Ações»; os vínculos não alteram o texto original."
      ],
      note: "Registros e instruções ficam fechados para modelos externos por padrão. O interruptor «Acesso aos modelos» na visualização abre o acesso e ainda exige as permissões da conexão.",
      keywords: ["memória", "registros", "instruções", "categoria", "contradições", "original", "edição"]
    },
    missing: {
      title: "Travessões e arquivos ausentes",
      summary: "Um travessão e um aviso de original ausente significam coisas diferentes: o primeiro indica que o arquivo não recebeu o valor de um campo; o segundo, que os bytes do arquivo não estavam na exportação.",
      steps: [
        "Um travessão «—» em uma coluna ou propriedade significa que o arquivo não recebeu esse valor da origem: por exemplo, uma conversa não tem data de criação, modelo, tamanho ou projeto guardados.",
        "Não é um registro vazio nem um erro de exibição. Se a data de criação for desconhecida, «Conversas» mostra «≈» pela primeira mensagem conhecida; uma data exata nunca é inventada.",
        "«Original não salvo» ao lado de um anexo ou «O original está indisponível» ao abrir significam que a referência existe, mas o arquivo não tem os bytes do arquivo.",
        "Verifique a exportação: os anexos podem não ter sido incluídos ou não estavam disponíveis para a origem. O arquivo não baixa arquivos do fornecedor nem reconstrói bytes ausentes pelo nome.",
        "Em «Configurações» → «Armazenamento», consulte «Links sem arquivo salvo» e clique em «Verificar arquivos do arquivo». Um arquivo salvo danificado ou ausente é restaurado de uma cópia de segurança verificada."
      ],
      note: "Se a visualização integrada não aceitar um arquivo, baixe o original e abra-o em um aplicativo adequado.",
      keywords: ["travessão", "—", "ausente", "link", "sem arquivo", "original não salvo", "indisponível", "≈"]
    },
    archive: {
      title: "Arquivo e remoção dos itens ativos",
      summary: "A seção «Arquivo» guarda objetos retirados das listas comuns. Você pode restaurá-los ou removê-los dos registros ativos preservando o original.",
      steps: [
        "Para tirar um material das listas de trabalho, selecione-o e escolha «Mover para o arquivo». Confirme: o objeto some das seções comuns, mas o conteúdo e os vínculos são mantidos.",
        "Em «Arquivo», escolha um objeto e clique em «Restaurar» ou «Voltar para a lista». Em uma conversa, o acesso aos modelos continua desativado após a restauração até você permitir à parte.",
        "«Excluir dos ativos» está disponível para conversas, memória e arquivos. O registro fica no arquivo com marca de exclusão; importar de novo não o devolve aos ativos.",
        "Para um objeto arquivado, o dono pode emitir uma autorização única: escolha a conexão e a duração, clique em «Emitir autorização» e entregue o identificador separado da chave. A autorização vale para uma requisição."
      ],
      note: "Objetos arquivados ficam ocultos da busca comum, dos anexos e da leitura por agentes. Arquivar um projeto ou uma biblioteca também os oculta do agente designado.",
      keywords: ["arquivo", "arquivar", "restaurar", "excluir dos ativos", "acesso único", "autorização"]
    },
    journal: {
      title: "Diário e sua largura",
      summary: "O diário à direita de «Configurações» mostra problemas ativos e o histórico de eventos, importações, conflitos e ações do dono.",
      steps: [
        "Abra «Configurações»: o diário fica à direita. No topo aparecem os problemas ativos com causa e ação possível; abaixo, o histórico de eventos.",
        "O filtro «Todos / Importantes / Críticos» muda os itens exibidos. «Atualizar», «Copiar» e «Salvar em arquivo» ajudam a compartilhar as informações sem redigitar.",
        "Arraste a borda esquerda do diário com o mouse ou foque-a e use as teclas ← e →. A largura é ajustável entre 280 e 2000 pixels.",
        "O botão de recolher reduz o diário a uma faixa estreita e restaura a largura escolhida ao expandir. Em uma janela estreita, a largura exibida é limitada temporariamente, mas o valor salvo não se perde.",
        "O botão «Ir para a seção» de um evento abre a área de configurações ou tarefas correspondente. O diário não substitui uma cópia de segurança."
      ],
      note: "A largura do diário é guardada nas configurações da interface e acompanha a pasta de trabalho. Valores acima do antigo limite de 640 pixels são aceitos.",
      keywords: ["diário", "largura", "histórico", "problemas", "eventos", "filtro", "640", "2000", "280"]
    },
    conflicts: {
      title: "Conflitos de importação",
      summary: "Um conflito surge quando o mesmo objeto chega em uma nova versão, mas o arquivo não consegue escolher o texto com segurança de forma automática.",
      steps: [
        "Abra «Configurações» → «Importação e coleta» → «Exportações originais» ou clique em «Abrir conflitos» no diário ou no resultado de uma importação.",
        "Encontre o registro em disputa e clique em «Comparar». O arquivo mostra a versão atual, a versão recebida da origem e, quando disponível, o original anterior.",
        "Se a conversa ou o registro foi editado à mão, leia as diferenças e escolha «Manter atual» ou «Aceitar nova». Você pode editar «Texto combinado» e clicar em «Salvar combinação».",
        "Se a origem não permitir uma correspondência confiável, estará disponível «Manter no original»: o registro não é inserido automaticamente e o arquivo fica nos originais.",
        "Uma decisão não pode ser reaberta: números de versão obsoletos são rejeitados. A ausência de um registro em um novo pacote nunca apaga nada."
      ],
      note: "Uma nova versão só é aceita automaticamente quando a data é comprovadamente mais recente e não há edições manuais. Com data igual ou desconhecida, o arquivo pede uma decisão. Você pode selecionar vários conflitos e aplicar uma decisão a todos os registros selecionados — o arquivo pede confirmação antes de aplicar, e rascunhos de mesclagem desatualizados são ignorados com um status próprio.",
      keywords: ["conflito", "comparar", "versão", "aceitar", "manter", "combinar", "importação"]
    },
    backup: {
      title: "Cópia de segurança e restauração",
      summary: "Uma cópia contém um dump do banco de dados, os originais conforme o manifesto, configurações verificáveis e somas de verificação. É opcional, mas protege contra perda de disco e erros.",
      steps: [
        "Abra «Configurações» → «Cópia de segurança». Ative «Criar cópias de segurança automaticamente», escolha uma pasta em outro meio físico e defina o intervalo e a retenção.",
        "Clique em «Fazer cópia agora» ou «Salvar». O intervalo 0 ativa somente o modo manual; reter por 0 dias significa para sempre. Cópias antigas sem composição conhecida não são excluídas.",
        "Para SFTP clique em «Cópia de segurança SFTP», guarde a chave de recuperação separada das cópias e informe servidor, pasta, usuário, senha e impressão digital da chave do host no formato SHA256:.",
        "Para restaurar, clique em «Restaurar cópia», escolha uma cópia local ou listada por SFTP e uma nova pasta vazia. O arquivo verifica o dump e cada original e depois abre um armazenamento separado.",
        "A restauração não sobrescreve o arquivo atual e desativa conexões e chaves de modelos antigas. Depois de abrir, confira anexos, permissões e agendamentos."
      ],
      note: "Chaves de API e segredos DPAPI não entram na cópia. Para restaurar em outro computador será preciso a chave de recuperação SFTP.",
      keywords: ["cópia", "backup", "restaurar", "sftp", "agendamento", "retenção"]
    },
    storage: {
      title: "Mudar o armazenamento",
      summary: "A pasta de trabalho do arquivo pode ser levada para outro disco local ou removível. A pasta antiga continua sendo o ponto de retorno.",
      steps: [
        "Abra «Configurações» → «Armazenamento» e clique em «Alterar localização». Escolha uma pasta vazia e separada em um disco local ou removível.",
        "Clique em «Validar localização»: o arquivo calcula o espaço necessário com folga e então «Mover arquivo» fica disponível.",
        "Confirme a mudança. O arquivo conclui as tarefas ativas, para o PostgreSQL, copia o cluster, os arquivos e as configurações locais, confere as somas de verificação e testa o novo banco.",
        "Após a verificação, a nova pasta é aberta. Se a gravação não retomar automaticamente, inicie o arquivo de novo com o mesmo comando ou atalho.",
        "Para voltar ao estado da pasta anterior, abra a mesma janela e clique em «Voltar à pasta anterior». Os dados novos ficam na pasta atual e aparecem se você alternar de novo."
      ],
      note: "Se o disco de trabalho estiver indisponível, feche o aplicativo e inicie-o com --storage-rollback; para uma pasta fora do padrão, acrescente o --data anterior. As pastas de cópia de segurança e SFTP não são substituídas na mudança.",
      keywords: ["mudança", "armazenamento", "alternância", "retorno", "rollback", "disco", "pasta"]
    },
    settings: {
      title: "Configurações",
      summary: "As configurações são agrupadas por categoria à esquerda, o formulário escolhido abre no centro e o diário de eventos fica à direita.",
      steps: [
        "«Geral»: idioma, aba inicial, início automático, abrir o arquivo ao iniciar, avisos de problemas, navegador do arquivo e «Iniciar assistente de configuração».",
        "«Aparência»: tema, fonte da interface, tamanho da fonte, densidade das listas, tamanho do texto das conversas e dos documentos e fonte do código. As mudanças valem na hora.",
        "«Armazenamento»: pasta atual, volume dos dados, espaço livre, verificação dos originais, assistente de organização, reindexação da busca e mudança.",
        "«Importação e coleta»: pasta dos registros do Codex e importação. «Cópia de segurança»: cópias, agendamento e SFTP.",
        "«Modelos de linguagem»: conexões, permissões de dados e tarefas, limites e teste de conexão. «Conexões e acesso»: agentes externos, extensão e rede local.",
        "«Categorias de conversas», «Tarefas atuais» e «Sobre»: renomear categorias, fila e agendamentos de LLM, versão, build, histórico de mudanças e verificação de atualizações em uma pasta."
      ],
      note: "Cada formulário salva apenas os próprios campos. Edições não salvas em outra categoria continuam no formulário até você trocar de seção ou fechar a página.",
      keywords: ["configurações", "geral", "aparência", "armazenamento", "cópia", "modelos", "categorias", "sobre"]
    },
    access: {
      title: "Acesso e privacidade",
      summary: "Por padrão o arquivo escuta somente em 127.0.0.1 e não envia materiais a modelos nem à rede. Os acessos são concedidos à parte e podem ser revogados.",
      steps: [
        "Em «Configurações» → «Conexões e acesso», abra «Conexões». Crie uma conexão separada para cada agente ou coletor, escolha o tipo, as coleções permitidas e uma coleção de escrita.",
        "A chave de conexão aparece uma única vez. Copie-a para as configurações do cliente; o arquivo guarda apenas o hash. Não entregue a um modelo chaves de coletor nem arquivos pessoais.",
        "Para um agente, atribua projetos e bibliotecas permitidos na conexão dele. O acesso a uma conversa ou material específico pode ser proibido em «Ações» ou na visualização; já a autorização de arquivo é emitida para uma requisição e um prazo limitado.",
        "O interruptor «Acesso aos modelos» na visualização de uma conversa, registro de memória ou instrução prevalece sobre a permissão de coleção. Perfis e coletores não têm rotas de leitura do histórico; um agente não pode editar nem excluir registros.",
        "Para acesso de outro dispositivo na rede local, ative «Acesso de agentes pela rede local», escolha um IPv4 privado e uma porta HTTPS, reinicie o arquivo e entregue ao cliente o endereço, a impressão digital do certificado e a chave. Após restaurar uma cópia, as conexões antigas são desativadas."
      ],
      note: "Ativar um LLM, enviar trechos e fazer operações pagas exigem ação do dono. O arquivo não publica dados nem acessa a nuvem sem as suas configurações.",
      keywords: ["acesso", "privacidade", "conexões", "agente", "chave", "coleções", "https", "rede local", "permissões"]
    },
    llm: {
      title: "Modelos de linguagem (LLM)",
      summary: "Os modelos são opcionais. O arquivo funciona sem eles, e mesmo um trecho curto só é enviado depois de você escolher o modelo e confirmar.",
      steps: [
        "Abra «Configurações» → «Modelos de linguagem» e clique em «Conectar modelo». Informe nome, tipo de API, endereço base, identificador do modelo e chave de API.",
        "Marque as coleções, origens e tipos de dados permitidos e depois as tarefas: busca, categorias de conversas, classificação de projetos e memória, análise de memória, análise de imagens ou agendamentos.",
        "Defina contexto, resposta máxima, limites de tokens e preços e salve. «Testar conexão» envia uma requisição de teste e consome o limite da conexão.",
        "Em «Busca», alterne para «Com LLM» e faça uma pergunta. Antes de enviar, o arquivo mostra modelo, coleções, dados e volume máximo; sem confirmação nada é enviado.",
        "Tarefas e sugestões ficam em «Configurações» → «Tarefas atuais», além de «Projetos», «Memória» e do assistente de organização. Aplicar sugestões nunca sobrescreve decisões manuais."
      ],
      note: "Alterar a conexão, as permissões ou os limites exige nova confirmação. Se uma tarefa falhar ou for parada, ela pausa e pode continuar a partir da posição salva.",
      keywords: ["llm", "modelo", "api", "chave", "limite", "tokens", "busca com llm", "agendamento", "análise"]
    },
    update: {
      title: "Atualização",
      summary: "A nova versão é instalada sobre o programa anterior com o mesmo usuário do Windows. O arquivo preserva os seus dados e o programa anterior para uma possível volta.",
      steps: [
        "Faça uma cópia de segurança e saia do arquivo pelo ícone da bandeja. Verifique se o programa antigo não está aberto e se os discos do arquivo e da instalação anterior estão disponíveis.",
        "Execute o instalador da nova versão com o mesmo usuário do Windows e mantenha a pasta do programa. Confira a pasta de dados ativos sugerida: em caso de dúvida, escolha a pasta existente do arquivo.",
        "Libere espaço: como referência, pelo menos quatro vezes o tamanho da pasta de dados atual mais 2 GiB no disco de dados, além de espaço em TEMP e ao lado do programa. Não desligue o computador nem execute o arquivo em paralelo.",
        "Aguarde o término. O instalador copia e verifica os dados, aplica migrações à cópia, guarda a versão anterior e só então troca a inicialização.",
        "Abra o arquivo, confira conversas, anexos, configurações e cópias e faça uma nova cópia de segurança. Nunca aponte o programa antigo para o banco atualizado."
      ],
      note: "As verificações de atualizações ficam em «Configurações» → «Sobre». O botão explícito verifica a pasta de instaladores escolhida e a memoriza; no primeiro uso, escolha a pasta. No mesmo painel, você pode ativar voluntariamente um agendamento local (1–720 horas): a verificação agendada apenas compara a versão e registra o resultado no diário, sem baixar nem instalar nada. O canal de rede permanece desligado até que uma fonte HTTPS confiável seja publicada e a confiança na assinatura seja configurada; não há download nem instalação automáticos pela rede. Execute o instalador manualmente; após uma interrupção, execute o mesmo instalador novamente e não apague marcadores nem pastas à mão.",
      keywords: ["atualização", "instalador", "versão", "migração", "retorno", "0.9.0", "agendamento", "diário", "rede"]
    },
    diagnostics: {
      title: "Diagnóstico",
      summary: "O estado do arquivo, o diário e a verificação de arquivos ajudam a entender o que aconteceu sem abrir o banco de dados à mão.",
      steps: [
        "O ícone «Configurações» na barra esquerda mostra a cor do estado, e a barra inferior «Estado do arquivo e das operações» informa quantas tarefas e problemas estão ativos.",
        "Em «Configurações» → «Sobre», clique em «Estado». Uma janela mostra versão, problemas atuais e o registro de falhas da sessão; o registro pode ser copiado ou salvo em arquivo.",
        "Em «Configurações» → «Armazenamento», clique em «Verificar arquivos do arquivo» para conferir as somas de verificação dos originais. O resultado mostra quantos arquivos foram verificados, quantos faltam e quantos estão danificados.",
        "O diário à direita de «Configurações» contém eventos de importação, conflitos, mudanças de estado e ações do dono. Encontre um evento, leia a causa e a ação possível e clique em «Ir para a seção».",
        "Em caso de erro do banco ou do serviço, reinicie o aplicativo pela bandeja. Se o problema se repetir, guarde o diário e o estado; não apague pastas nem arquivos de serviço à mão."
      ],
      note: "A verificação de arquivos e a restauração não substituem uma cópia de segurança. O diagnóstico não envia dados para fora.",
      keywords: ["diagnóstico", "estado", "diário", "verificar arquivos", "erro", "somas de verificação", "versão"]
    }
  }
};
