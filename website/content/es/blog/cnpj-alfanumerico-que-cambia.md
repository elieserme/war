---
title: "CNPJ alfanumérico: qué cambia para tu empresa"
date: 2026-11-03
author: "Equipo decisao.net"
authorImage: "/cache/images/shared/mark.svg"
categories: ["Impuestos", "Tecnología"]
tags: ["CNPJ", "Receita Federal", "Registros"]
image: "/cache/images/blog/cnpj-alfanumerico.png"
readTime: 4
description: "Desde julio de 2026, la Receita Federal emite números de CNPJ con letras y números. Conoce el nuevo formato y qué debes revisar en tus sistemas y registros."
keywords: ["CNPJ alfanumérico", "Receita Federal", "registro de clientes", "ERP", "2026"]
translationKey: "blog-alphanumeric-cnpj"
---

### Introducción

A partir de julio de 2026, la Receita Federal comenzó a emitir el CNPJ en un nuevo formato, con letras y números. El cambio fue necesario porque las combinaciones numéricas se están agotando. Para quienes ya tienen CNPJ, no cambia nada en su número; pero todos los sistemas que reciben y validan números de CNPJ deben aceptar el nuevo formato.

### Cómo es el nuevo CNPJ

El CNPJ sigue teniendo 14 caracteres:

1. Los **8 primeros** identifican a la empresa (la raíz).
2. Los **4 siguientes** identifican al establecimiento (casa matriz o sucursal).
3. Los **2 últimos** son los dígitos verificadores.

La diferencia es que los 12 primeros caracteres pueden incluir letras mayúsculas y números. Los dos dígitos verificadores siguen siendo numéricos, calculados mediante el módulo 11, utilizando ahora el valor de cada carácter en la tabla ASCII menos 48 (así, los números mantienen el mismo valor de antes y las letras adquieren valores propios).

### Qué cambia para tu empresa

#### Si ya tienes CNPJ

Nada. Los CNPJ numéricos siguen siendo válidos y no serán reemplazados.

#### Si vendes a otras empresas

Tus nuevos clientes y proveedores pueden tener un CNPJ alfanumérico. El sistema de ventas, el registro de clientes, la emisión de facturas y los boletos de cobro deben aceptar letras en ese campo.

#### Si usas hojas de cálculo

Cuidado con las columnas con formato numérico: pueden rechazar o alterar un CNPJ con letras. Guarda el CNPJ como texto, sin puntuación y en mayúsculas.

### Qué revisar en tus sistemas

- ¿El campo de CNPJ acepta letras?
- ¿Se actualizó la validación de los dígitos verificadores?
- ¿Las búsquedas encuentran al cliente mediante el CNPJ alfanumérico?
- ¿Las integraciones (bancos, emisores de facturas, contabilidad) ya soportan el nuevo formato?

### ¿Y en decisao.net?

decisao.net ya acepta y valida el CNPJ alfanumérico en todos los registros: empresa, clientes y proveedores. El número se guarda sin puntuación y en mayúsculas, la validación aplica el nuevo cálculo de dígitos verificadores y la consulta automática de datos fiscales funciona con ambos formatos.

### Conclusión

El CNPJ alfanumérico es un cambio silencioso, pero puede bloquear registros y ventas en sistemas desactualizados. Revisa tus sistemas y hojas de cálculo ahora, antes de que aparezca en el mostrador el primer cliente con el nuevo formato.
