# certs/

Montada em `/certs` (somente leitura). Os arquivos não vão para o git.

| Arquivo | O quê | Onde obter |
| --- | --- | --- |
| `origin.pem` | Certificado de origem (Origin CA) do hostname da API | Cloudflare → SSL/TLS → Origin Server → Create Certificate |
| `origin-key.pem` | Chave privada do certificado acima | gerada junto |
| `cloudflare-aop-ca.pem` | CA dos certificados de cliente do Authenticated Origin Pulls | https://developers.cloudflare.com/ssl/origin-configuration/authenticated-origin-pull/set-up/zone-level/ (`authenticated_origin_pull_ca.pem`) |

Depois de copiar: `sudo chown -R 1654 certs` (usuário `app` da imagem).
