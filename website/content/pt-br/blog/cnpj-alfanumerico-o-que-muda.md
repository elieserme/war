---
title: "CNPJ alfanumérico: o que muda para a sua empresa"
date: 2026-11-03
author: "Equipe decisao.net"
authorImage: "/cache/images/shared/mark.svg"
categories: ["Tributos", "Tecnologia"]
tags: ["CNPJ", "Receita Federal", "Cadastros"]
image: "/cache/images/blog/cnpj-alfanumerico.png"
readTime: 4
description: "Desde julho de 2026, a Receita Federal emite CNPJs com letras e números. Entenda o novo formato e o que verificar nos seus sistemas e cadastros."
keywords: ["CNPJ alfanumérico", "Receita Federal", "cadastro de clientes", "ERP", "2026"]
translationKey: "blog-alphanumeric-cnpj"
---

### Introdução

A partir de julho de 2026, a Receita Federal passou a emitir o CNPJ em um novo formato, com letras e números. A mudança foi necessária porque as combinações numéricas estão se esgotando. Para quem já tem CNPJ, nada muda no número; mas todos os sistemas que recebem e validam CNPJs precisam aceitar o novo formato.

### Como é o novo CNPJ

O CNPJ continua com 14 caracteres:

1. Os **8 primeiros** identificam a empresa (a raiz).
2. Os **4 seguintes** identificam o estabelecimento (matriz ou filial).
3. Os **2 últimos** são os dígitos verificadores.

A diferença é que os 12 primeiros caracteres podem ter letras maiúsculas e números. Os dois dígitos verificadores continuam numéricos, calculados pelo módulo 11, agora usando o valor de cada caractere na tabela ASCII menos 48 (assim, os números valem o mesmo de antes, e as letras ganham valores próprios).

### O que muda para a sua empresa

#### Se você já tem CNPJ

Nada. Os CNPJs numéricos continuam válidos e não serão substituídos.

#### Se você vende para outras empresas

Os seus clientes e fornecedores novos podem ter CNPJ alfanumérico. O sistema de vendas, o cadastro de clientes, a emissão de notas e os boletos precisam aceitar letras nesse campo.

#### Se você usa planilhas

Cuidado com colunas formatadas como número: elas podem recusar ou alterar um CNPJ com letras. Guarde o CNPJ como texto, sem pontuação e em maiúsculas.

### O que verificar nos seus sistemas

- O campo de CNPJ aceita letras?
- A validação dos dígitos verificadores foi atualizada?
- As buscas encontram o cliente pelo CNPJ alfanumérico?
- As integrações (bancos, emissores de nota, contabilidade) já suportam o novo formato?

### E na decisao.net?

A decisao.net já aceita e valida o CNPJ alfanumérico em todos os cadastros: empresa, clientes e fornecedores. O número é guardado sem pontuação e em maiúsculas, a validação usa o novo cálculo dos dígitos verificadores e a consulta automática de dados cadastrais funciona com os dois formatos.

### Conclusão

O CNPJ alfanumérico é uma mudança silenciosa, mas que pode travar cadastros e vendas em sistemas desatualizados. Confira os seus sistemas e planilhas agora, antes que o primeiro cliente com o novo formato apareça no balcão.
