---
title: "Alphanumeric CNPJ: What Changes for Your Business"
date: 2026-11-03
author: "decisao.net Team"
authorImage: "/cache/images/shared/mark.svg"
categories: ["Taxes", "Technology"]
tags: ["CNPJ", "Receita Federal", "Records"]
image: "/cache/images/blog/cnpj-alfanumerico.png"
readTime: 4
description: "Since July 2026, Brazil's Federal Revenue Service (Receita Federal) has been issuing CNPJs with letters and numbers. Understand the new format and what to check in your systems and records."
keywords: ["alphanumeric CNPJ", "Receita Federal", "customer records", "ERP", "2026"]
translationKey: "blog-alphanumeric-cnpj"
---

### Introduction

Starting in July 2026, Brazil's Federal Revenue Service (Receita Federal) began issuing the CNPJ (Brazil's national corporate taxpayer registry ID) in a new format combining letters and numbers. The change became necessary because numeric-only combinations are running out. For businesses that already have a CNPJ, their number does not change—but every system that receives and validates CNPJs must support the new format.

### How the new CNPJ works

The CNPJ still has 14 characters:

1. The **first 8 characters** identify the company (the root).
2. The **next 4 characters** identify the establishment (headquarters or branch).
3. The **last 2 characters** are the check digits.

The difference is that the first 12 characters can now include uppercase letters as well as numbers. The two check digits remain numeric, calculated using modulo 11—now based on each character's ASCII value minus 48 (so digits keep the same values as before, while letters receive their own distinct values).

### What changes for your business

#### If you already have a CNPJ

Nothing changes. Existing numeric CNPJs remain valid and will not be replaced.

#### If you sell to other businesses

Your new customers and suppliers may have an alphanumeric CNPJ. Your sales software, customer database, invoicing system, and payment slips (boletos) must accept letters in that field.

#### If you use spreadsheets

Watch out for columns formatted as numbers: they may reject or corrupt a CNPJ containing letters. Store CNPJs as text, without punctuation, and in uppercase.

### What to check in your systems

- Does the CNPJ field accept letters?
- Has the check-digit validation been updated?
- Can searches find customers by an alphanumeric CNPJ?
- Do your integrations (banks, invoicing tools, accounting software) already support the new format?

### What about decisao.net?

decisao.net already accepts and validates alphanumeric CNPJs across all records: your company profile, customers, and suppliers. Numbers are stored without punctuation and in uppercase, validation uses the updated check-digit calculation, and automatic company data lookup works with both formats.

### Conclusion

The alphanumeric CNPJ is a quiet change, yet one that can stall registrations and sales in outdated software. Review your systems and spreadsheets now—before the first customer with the new format walks up to the counter.
