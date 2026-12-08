---
title: "Contato"
seoTitle: "Contato || decisao.net"
description: "decisao.net - ERP online para micro e pequenas empresas: estoque, vendas e PDV, compras, ordens de serviço, financeiro e relatórios em um só lugar, no navegador."
keywords: ["ERP", "ERP para pequenas empresas", "sistema de gestão", "controle de estoque", "PDV", "ordem de serviço", "contas a pagar e receber", "fluxo de caixa", "MEI", "Simples Nacional", "decisao.net"]
layout: "static"
url: "/br/contato.html"
bodyClass: "bg-background-3 dark:bg-background-7"
cta:
  darkBg: '5'
  bg: white
  aria: Use Case Overview
  badge: yellow
  badgeText: Começar
  headline: "Organize a gestão da sua empresa com a decisao.net"
  highlight: false
  lead: Crie sua conta e comece a controlar estoque, vendas e financeiro em poucos minutos.
  button: Começar
  point1: Sem cartão de crédito necessário
  point2: Teste grátis de 14 dias
  placeholder: Digite seu e-mail
---

      <!-- =========================
Contact
===========================-->
<section
  class="pt-32 pb-14 sm:pt-36 md:pt-42 md:pb-16 lg:pb-20 xl:pt-[180px] xl:pb-[100px]"
  aria-label="Informações de contato e formulário"
>
  <div class="main-container">
    <div class="space-y-[70px]">
      <!-- heading  -->
      <div class="mx-auto max-w-[680px] space-y-3 text-center">
        <h2 data-ns-animate data-delay="0.2">Fale com a nossa equipe</h2>
        <p data-ns-animate data-delay="0.3">
          Quer conhecer o sistema, tirar uma dúvida sobre os planos ou precisa de ajuda para configurar a sua empresa? Mande uma mensagem: respondemos em dias úteis, em português, com gente que entende de pequena empresa.
        </p>
      </div>

      <div
        class="flex flex-col items-center justify-center gap-10 lg:flex-row lg:items-start lg:gap-8 xl:gap-[70px]"
      >
        <!-- contact info cards  -->
        <div data-ns-animate data-delay="0.4" class="flex flex-col gap-8 md:flex-row lg:flex-col">
          <!-- contact info one  -->
          <div
            class="bg-secondary dark:bg-background-6 relative w-full space-y-6 overflow-hidden rounded-[20px] p-11 text-center md:max-w-[371px]"
          >
            <!-- bg overlay  -->
            <figure
              class="pointer-events-none absolute top-[-187px] left-[174px] size-[350px] -rotate-[78deg] overflow-hidden select-none"
            >
              <img
                src="/cache/images/ns-img-510.png"
                alt="Detalhe decorativo"
                class="size-full object-cover"
              />
            </figure>
            <figure class="mx-auto size-10 overflow-hidden">
              <img
                src="/cache/images/icons/home.svg"
                alt="Ícone de endereço"
                class="size-full object-cover"
              />
            </figure>

            <div class="space-y-2.5">
              <p class="text-heading-6 text-accent">Nosso endereço</p>
              <p class="text-accent/60">São Paulo, SP — Brasil</p>
            </div>
          </div>

          <!-- contact info two  -->
          <div
            class="card-item bg-secondary dark:bg-background-6 relative w-full overflow-hidden rounded-[20px] p-11 text-center md:max-w-[371px]"
          >
            <!-- bg overlay  -->
            <figure
              class="pointer-events-none absolute top-[-206px] left-[-36px] size-[350px] rotate-[62deg] overflow-hidden select-none"
            >
              <img
                src="/cache/images/ns-img-509.png"
                alt="Detalhe decorativo"
                class="size-full object-cover"
              />
            </figure>

            <div class="space-y-6">
              <figure class="mx-auto size-10 overflow-hidden">
                <img
                  src="/cache/images/icons/mail-open.svg"
                  alt="Ícone de e-mail"
                  class="size-full object-cover"
                />
              </figure>

              <div class="space-y-2.5">
                <p class="text-heading-6 text-accent">Envie um e-mail</p>
                <p class="text-accent/60">
                  <a href="mailto:info@decisao.net">info@decisao.net</a>
                </p>
              </div>
            </div>
          </div>

          <!-- contact info three  -->
          <div
            class="bg-secondary dark:bg-background-6 relative w-full overflow-hidden rounded-[20px] p-11 text-center md:max-w-[371px]"
          >
            <!-- bg-overlay  -->
            <figure
              class="pointer-events-none absolute top-[-264px] left-[-255px] size-[450px] select-none"
            >
              <img src="/cache/images/ns-img-498.png" alt="Detalhe decorativo" />
            </figure>

            <div class="space-y-6">
              <figure class="mx-auto size-10 overflow-hidden">
                <img
                  src="/cache/images/icons/phone-right.svg"
                  alt="Ícone de telefone"
                  class="size-full object-cover"
                />
              </figure>

              <div class="space-y-2.5">
                <p class="text-heading-6 text-accent">Ligue para nós</p>
                <p class="text-accent/60">
                  <a href="tel:+5511966010101">+55 11 966 010101</a>
                </p>
              </div>
            </div>
          </div>
        </div>

        <!-- contact form  -->
        <div
          data-ns-animate
          data-delay="0.3"
          class="dark:bg-background-6 mx-auto w-full max-w-[847px] rounded-4xl bg-white p-6 md:p-8 lg:p-11"
        >
          <form action="{{< api-contact >}}" method="POST" data-contact-form data-locale="pt-br" class="space-y-8">
            <div class="hidden" aria-hidden="true">
              <label for="website">Website</label>
              <input type="text" id="website" name="website" tabindex="-1" autocomplete="off" />
            </div>
            <!-- name and phone number  -->
            <div class="flex flex-col items-center justify-between gap-8 md:flex-row">
              <!--  name -->
              <div class="w-full space-y-2 lg:max-w-[364px]">
                <label
                  for="fullname"
                  class="text-tagline-2 text-secondary dark:text-accent block font-medium"
                  >Seu nome</label
                >
                <input
                  type="text"
                  id="fullname"
                  name="fullname"
                  placeholder="Digite seu nome"
                  required
                  autocomplete="name"
                  class="dark:focus-visible:border-stroke-4/20 dark:border-stroke-7 dark:bg-background-6 border-stroke-3 bg-background-1 text-tagline-2 placeholder:text-secondary/60 focus:border-secondary placeholder:text-tagline-2 dark:placeholder:text-accent/60 dark:text-accent h-[48px] w-full rounded-full border px-[18px] py-3 font-normal placeholder:font-normal focus:outline-none xl:h-[41px]"
                />
              </div>

              <!-- number -->
              <div class="w-full max-w-[364px] space-y-2">
                <label
                  for="number"
                  class="text-tagline-2 text-secondary dark:text-accent block font-medium"
                  >Seu telefone ou WhatsApp</label
                >
                <input
                  type="text"
                  id="number"
                  name="number"
                  placeholder="Digite seu telefone"
                  required
                  autocomplete="tel"
                  class="dark:focus-visible:border-stroke-4/20 dark:border-stroke-7 dark:bg-background-6 border-stroke-3 bg-background-1 text-tagline-2 placeholder:text-secondary/60 focus:border-secondary placeholder:text-tagline-2 dark:placeholder:text-accent/60 dark:text-accent h-[48px] w-full rounded-full border px-[18px] py-3 font-normal placeholder:font-normal focus:outline-none xl:h-[41px]"
                />
              </div>
            </div>

            <!-- email  -->
            <div class="space-y-2">
              <label
                for="email"
                class="text-tagline-2 text-secondary dark:text-accent block font-medium"
                >Endereço de e-mail</label
              >
              <input
                type="email"
                id="email"
                name="email"
                placeholder="Digite seu e-mail"
                required
                autocomplete="email"
                class="dark:focus-visible:border-stroke-4/20 dark:border-stroke-7 dark:bg-background-6 border-stroke-3 bg-background-1 text-tagline-2 placeholder:text-secondary/60 focus:border-secondary placeholder:text-tagline-2 dark:placeholder:text-accent/60 dark:text-accent h-[48px] w-full rounded-full border px-[18px] py-3 font-normal placeholder:font-normal focus:outline-none xl:h-[41px]"
              />
            </div>

            <!-- subject  -->
            <div class="space-y-2">
              <label
                for="subject"
                class="text-tagline-2 text-secondary dark:text-accent block font-medium"
                >Assunto</label
              >
              <input
                type="text"
                id="subject"
                name="subject"
                placeholder="Digite seu assunto"
                required
                class="dark:focus-visible:border-stroke-4/20 dark:border-stroke-7 dark:bg-background-6 border-stroke-3 bg-background-1 text-tagline-2 placeholder:text-secondary/60 focus:border-secondary placeholder:text-tagline-2 dark:placeholder:text-accent/60 dark:text-accent h-[48px] w-full rounded-full border px-[18px] py-3 font-normal placeholder:font-normal focus:outline-none xl:h-[41px]"
              />
            </div>

            <!-- message -->
            <div class="space-y-2">
              <label
                for="message"
                class="text-tagline-2 text-secondary dark:text-accent block font-medium"
                >Escreva sua mensagem</label
              >
              <textarea
                id="message"
                name="message"
                rows="7"
                placeholder="Digite sua mensagem"
                required
                class="dark:bg-background-6 dark:border-stroke-7 border-stroke-3 bg-background-1 text-tagline-2 placeholder:text-secondary/60 focus:border-secondary dark:focus-visible:border-stroke-4/20 placeholder:text-tagline-2 dark:placeholder:text-accent/60 dark:text-accent w-full rounded-xl border px-[18px] py-3 font-normal placeholder:font-normal focus:outline-none"
              ></textarea>
            </div>

            <!-- terms checkbox -->
            <fieldset class="mb-4 flex items-center gap-2">
              <label for="terms" class="flex items-center gap-x-3">
                <input id="terms" type="checkbox" class="peer sr-only" required />
                <span
                  class="border-stroke-3 dark:border-stroke-7 after:bg-primary-500 peer-checked:border-primary-500 relative size-4 cursor-pointer rounded-full border after:absolute after:top-1/2 after:left-1/2 after:size-2.5 after:-translate-x-1/2 after:-translate-y-1/2 after:rounded-full after:opacity-0 peer-checked:after:opacity-100"
                ></span>
              </label>
              <label
                for="terms"
                class="text-tagline-3 text-secondary/60 dark:text-accent/60 cursor-pointer"
              >
                Concordo com os
                <a
                  href="/br/termos-condicoes.html"
                  target="_blank"
                  rel="noopener noreferrer"
                  class="text-primary-500 text-tagline-3 underline"
                  >termos e condições</a
                >
              </label>
            </fieldset>

            <!-- status feedback -->
            <div
              data-contact-feedback
              role="status"
              aria-live="polite"
              class="hidden rounded-2xl border px-4 py-3 text-tagline-2"
            ></div>

            <!-- submit button -->
            <button
              type="submit"
              class="btn btn-md btn-secondary hover:btn-primary dark:btn-accent w-full first-letter:uppercase before:content-none"
            >
              Enviar
            </button>
          </form>
        </div>
      </div>
    </div>
  </div>
</section>
