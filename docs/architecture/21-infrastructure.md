# Infraestrutura e recuperação

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](22-testing.md)

## Topologia de piloto proposta

| Ambiente | Recursos informados | Responsabilidade inicial |
|---|---|---|
| OCI Ampere ARM64 | 2 OCPUs, 12 GB | PostgreSQL, API JIT, Worker, Caddy e aplicações estáticas |
| Duas AMD Micro | 1 GB por VM | Monitoramento leve em uma, site e status na outra |
| Proxmox x64 | Xeon E3-1265L, 16 GB, SSD SATA de 500 GB sem RAID | Homologação, métricas, cópias e exercícios de recuperação |
| Infraestrutura local | IP dinâmico, link de 1 Gbps, 4G e nobreak | Operação complementar, fora do caminho das requisições do piloto |

Manter aplicação e PostgreSQL na mesma infraestrutura com baixa latência. A VM principal é ponto único de falha. A [franquia OCI](https://docs.oracle.com/en-us/iaas/Content/FreeTier/freetier_topic-Always_Free_Resources.htm) é compartilhada e pode mudar. Conferir volumes, espaço para WAL, arquivos e política de recuperação de instâncias ociosas. Não prometer disponibilidade comercial com base nessa topologia.

## Publicação

Docker Compose para hosts de aplicação. PostgreSQL dedicado na VM do piloto, com orçamento de memória medido junto da API e do Worker. Testar imagens `linux-arm64` e `linux-x64`. O [Dockerfile em core](../../core/Dockerfile) seleciona arm64 ou x64 segundo TARGETARCH. O [Dockerfile de backend](../../archive/backend/Dockerfile) atual usa AOT. Adaptar runtime e pipeline para JIT antes do deploy.

Separar desenvolvimento, homologação e produção. Registrar imagens imutáveis. Executar testes, aplicar migração compatível em processo único, implantar, conferir saúde e venda sintética em ambiente apropriado. A reversão do binário requer schema compatível.

## Cópias e ensaio de recuperação

- pgBackRest, backup completo semanal, diferencial diário, incremental a cada seis horas e arquivamento contínuo de WAL como proposta. Restaurar fisicamente em plataforma compatível. Manter também cópia lógica por `pg_dump` para x64, papéis e extensões documentados.
- Copiar objetos e manifestos fora da conta principal. Separar XMLs, arquivos de clientes e exportações temporárias. Validar existência e integridade após restaurar.
- Semanalmente restaurar em destino isolado, sem transmissões fiscais, pagamentos ou e-mails. Conferir contagens por empresa, balancete, estoque, último evento e amostra de XMLs. Registrar tempo real e última operação recuperada.
- Metas de RPO de 5 minutos e RTO de 60 minutos ainda precisam de demonstração. Uma cópia lógica periódica sozinha não sustenta essas metas. Simular perda da A1 e indisponibilidade do link principal.

Monitorar p95/p99, CPU, memória, disco, espera no pool, WAL, fila mais antiga, transmissão incerta, vencimento de A1, sincronização e última restauração. Antes de clientes pagantes, rever capacidade, redundância e recuperação com os dados do piloto.
