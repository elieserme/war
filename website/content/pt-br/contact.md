---
title: "Contato"
seoTitle: "Contato - Seguros || Nexsas"
description: "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Construído com Tailwind CSS, apresentando design responsivo, fluxos de autenticação, páginas de preços e componentes de UI modernos. Perfeito para aplicações web e produtos digitais."
keywords: ["SaaS templates", "HTML templates", "Tailwind CSS templates", "startup templates", "web application templates", "responsive design", "authentication pages", "pricing pages", "modern UI", "Nexsas", "business templates", "landing page templates", "React templates"]
layout: "static"
url: "/pt-br/contato.html"
bodyClass: "bg-background-3 dark:bg-background-7"
---

      <!-- =========================
Contact
===========================-->
<section
  class="pt-32 pb-14 sm:pt-36 md:pt-42 md:pb-16 lg:pb-20 xl:pt-[180px] xl:pb-[100px]"
  aria-label="Contact Information and Form"
>
  <div class="main-container">
    <div class="space-y-[70px]">
      <!-- heading  -->
      <div class="mx-auto max-w-[680px] space-y-3 text-center">
        <h2 data-ns-animate data-delay="0.2">Entre em contato com nossa equipe de suporte para obter ajuda.</h2>
        <p data-ns-animate data-delay="0.3">
          Se você tem alguma dúvida, precisa de assistência técnica ou apenas deseja orientação, nossa
          equipe de suporte está aqui para ajudar. Estamos disponíveis 24 horas por dia para fornecer suporte rápido e
          amigável.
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
                alt="Decorative gradient overlay"
                class="size-full object-cover"
              />
            </figure>
            <figure class="mx-auto size-10 overflow-hidden">
              <img
                src="/cache/images/icons/home.svg"
                alt="Office location icon"
                class="size-full object-cover"
              />
            </figure>

            <div class="space-y-2.5">
              <p class="text-heading-6 text-accent">Nosso Endereço</p>
              <p class="text-accent/60">2464 Royal Ln. Mesa, New Jersey 45463</p>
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
                alt="Decorative gradient overlay"
                class="size-full object-cover"
              />
            </figure>

            <div class="space-y-6">
              <figure class="mx-auto size-10 overflow-hidden">
                <img
                  src="/cache/images/icons/mail-open.svg"
                  alt="Email icon"
                  class="size-full object-cover"
                />
              </figure>

              <div class="space-y-2.5">
                <p class="text-heading-6 text-accent">Envie-nos um Email</p>
                <p class="text-accent/60">
                  <a href="mailto:hello@Nexsas.com">hello@Nexsas.com</a>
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
              <img src="/cache/images/ns-img-498.png" alt="Decorative gradient overlay" />
            </figure>

            <div class="space-y-6">
              <figure class="mx-auto size-10 overflow-hidden">
                <img
                  src="/cache/images/icons/phone-right.svg"
                  alt="Phone icon"
                  class="size-full object-cover"
                />
              </figure>

              <div class="space-y-2.5">
                <p class="text-heading-6 text-accent">Ligue para Nós</p>
                <p class="text-accent/60">
                  <a href="tel:+391035256845933">+391 (0)35 2568 4593</a>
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
          <form action="/pt-br/index.html" method="POST" class="space-y-8">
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
                  >Seu número</label
                >
                <input
                  type="text"
                  id="number"
                  name="number"
                  placeholder="Digite seu número"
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
                >Endereço de email</label
              >
              <input
                type="email"
                id="email"
                name="email"
                placeholder="Digite seu email"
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
                <a href="#" class="text-primary-500 text-tagline-3 underline"
                  >termos e condições</a
                >
              </label>
            </fieldset>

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

      <!-- =========================
Conatct Map
===========================-->
<section
  class="md:pt-[80px] lg:pt-[100px] pb-[100px] md:pb-[150px] lg:pb-[200px]"
  aria-label="Location Map"
>
  <div class="main-container">
    <div
      data-ns-animate
      data-delay="0.1"
      class="rounded-[20px] bg-white dark:bg-background-6 p-2.5"
    >
      <div id="map" class="w-full min-h-[300px] overflow-hidden rounded-2xl lg:min-h-[566px]"></div>
    </div>
  </div>
</section>

      <!-- =========================
CTA v1 section
===========================-->
<section class="py-[50px] md:py-20 lg:py-28 dark:bg-background-5 bg-white" aria-label="Use Case Overview">
  <div class="main-container">
    <div class="flex items-center flex-col lg:flex-row justify-between">
      <div
        class="xl:max-w-[650px] lg:max-w-[476px] max-[400px]:max-w-[300px] w-full space-y-5 text-center lg:text-left"
      >
        <span data-ns-animate data-delay="0.3" class="badge badge-green badge-yellow-v2"
          >Começar</span
        >
        <div class="space-y-3">
          <h2
            data-ns-animate
            data-delay="0.4"
            class="text-secondary dark:text-accent text-heading-5 sm:text-heading-4 lg:text-heading-2"
          >
            Crie um site completo com a assistência
            <span class="text-primary-500 hidden"></span>
          </h2>
          <p data-ns-animate data-delay="0.5">Comece seu teste grátis hoje e veja suas ideias ganharem vida de forma fácil e criativa.</p>
        </div>
      </div>

      <div
        class="lg:basis-[466px] space-y-6 md:ml-0 xl:ml-[100px] pt-[40px] lg:pt-[67px] w-full sm:w-[80%] md:w-[60%]"
      >
        <form
          data-ns-animate
          data-delay="0.6"
          action="#"
          method="post"
          class="flex items-center flex-col gap-5 sm:flex-row justify-start lg:gap-3"
        >
          <input
            type="email"
            name="email"
            id="userEmail-cta-v1"
            placeholder="Digite seu email"
            required
            class="px-[18px] shadow-1 h-12 py-3 placeholder:text-secondary/50 rounded-full border border-stroke-1 lg:max-w-[340px] md:w-[71%] w-full max-[376px]:w-full dark:border-stroke-7 dark:placeholder:text-accent/60 focus:outline-none focus:border-primary-600 dark:focus:border-primary-400 dark:text-accent placeholder:font-normal font-normal"
          />

          <button
            type="submit"
            class="btn btn-md btn-primary h-12 w-full sm:w-[28%] lg:w-auto hover:btn-secondary dark:hover:btn-accent"
          >
            <span>Começar</span>
          </button>
        </form>
        <ul
          class="flex flex-row items-center justify-center gap-x-4 sm:gap-x-6 sm:gap-y-0 gap-y-5 lg:justify-start"
        >
          <li data-ns-animate data-delay="0.7" class="flex items-center justify-center gap-2">
            <span
              class="size-[18px] bg-secondary dark:bg-accent rounded-full flex items-center justify-center shrink-0"
            >
              <svg
                xmlns="http://www.w3.org/2000/svg"
                width="10"
                height="7"
                viewBox="0 0 10 7"
                fill="none"
                aria-hidden="true"
                class="fill-white dark:fill-secondary"
              >
                <path
                  d="M4.31661 6.75605L9.74905 1.42144C10.0836 1.0959 10.0836 0.569702 9.74905 0.244158C9.41446 -0.081386 8.87363 -0.081386 8.53904 0.244158L3.7116 4.99012L1.46096 2.78807C1.12636 2.46253 0.585538 2.46253 0.250945 2.78807C-0.0836483 3.11362 -0.0836483 3.63982 0.250945 3.96536L3.1066 6.75605C3.27347 6.91841 3.49253 7 3.7116 7C3.93067 7 4.14974 6.91841 4.31661 6.75605Z"
                />
              </svg>
            </span>
            <p class="text-tagline-3 sm:text-tagline-2">Sem cartão de crédito necessário</p>
          </li>
          <li data-ns-animate data-delay="0.8" class="flex items-center justify-center gap-2">
            <span
              class="size-[18px] bg-secondary dark:bg-accent rounded-full flex items-center justify-center shrink-0"
            >
              <svg
                xmlns="http://www.w3.org/2000/svg"
                width="10"
                height="7"
                viewBox="0 0 10 7"
                fill="none"
                aria-hidden="true"
                class="fill-white dark:fill-secondary"
              >
                <path
                  d="M4.31661 6.75605L9.74905 1.42144C10.0836 1.0959 10.0836 0.569702 9.74905 0.244158C9.41446 -0.081386 8.87363 -0.081386 8.53904 0.244158L3.7116 4.99012L1.46096 2.78807C1.12636 2.46253 0.585538 2.46253 0.250945 2.78807C-0.0836483 3.11362 -0.0836483 3.63982 0.250945 3.96536L3.1066 6.75605C3.27347 6.91841 3.49253 7 3.7116 7C3.93067 7 4.14974 6.91841 4.31661 6.75605Z"
                />
              </svg>
            </span>
            <p class="text-tagline-3 sm:text-tagline-2">Teste grátis de 14 dias</p>
          </li>
        </ul>
      </div>
    </div>
  </div>
</section>