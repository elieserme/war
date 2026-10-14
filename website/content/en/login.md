---
title: "Login"
seoTitle: "Login - Insurance || Nexsas"
description: "Nexsas - the ultimate collection of 35+ premium HTML templates for SaaS businesses and startups. Built with Tailwind CSS, featuring responsive design, authentication flows, pricing pages, and modern UI components. Perfect for web applications and digital products."
keywords: ["SaaS templates", "HTML templates", "Tailwind CSS templates", "startup templates", "web application templates", "responsive design", "authentication pages", "pricing pages", "modern UI", "Nexsas", "business templates", "landing page templates", "React templates"]
layout: "static"
url: "/en/login.html"
bodyClass: "bg-background-3 dark:bg-background-7"
cta:
  darkBg: '5'
  bg: white
  aria: Use Case Overview
  badge: yellow
  badgeText: Get started
  headline: Build a complete website using the assistance
  highlight: false
  lead: Start your free trial today and see your ideas come to life easily and creatively.
  button: Get started
  point1: No credit card required
  point2: 14-Day free trial
  placeholder: Enter your email
---

      <!-- =========================
Login hero v4 section
===========================-->
<section class="lg:pt-[180px] pt-[120px] lg:pb-[100px] pb-[70px]">
  <div class="main-container">
    <div class="max-w-[930px] mx-auto w-full">
      <div
        class="bg-white dark:bg-black rounded-4xl overflow-hidden flex items-center gap-16 py-2.5 pr-2.5"
      >
        <div data-ns-animate data-delay="0.1" class="max-w-[400px] w-full py-14 px-8">
          <form class="mb-6">
            <fieldset class="space-y-2 mb-4">
              <label
                for="email"
                class="block text-tagline-2 font-medium text-secondary dark:text-accent select-none"
              >
                Your email
              </label>
              <input type="email" id="email" class="auth-form-input" placeholder="Email address" />
            </fieldset>
            <fieldset class="space-y-2 mb-3">
              <label
                for="password"
                class="block text-tagline-2 font-medium text-secondary dark:text-accent select-none"
              >
                Password
              </label>
              <input
                type="password"
                id="password"
                class="auth-form-input"
                placeholder="At least 8 characters"
              />
            </fieldset>
            <div class="flex items-center justify-between">
              <label class="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" name="terms" required class="peer sr-only" />
                <span
                  class="size-5 rounded-full border border-stroke-3 dark:border-stroke-7 relative after:absolute after:size-3 after:bg-primary-500 after:rounded-full after:top-1/2 after:left-1/2 after:-translate-x-1/2 after:-translate-y-1/2 after:opacity-0 peer-checked:after:opacity-100 peer-checked:border-primary-500 cursor-pointer"
                ></span>
                <span
                  class="text-tagline-2 text-secondary dark:text-accent font-medium select-none"
                >
                  Remember me
                </span>
              </label>

              <a
                href="#"
                class="text-tagline-2 text-secondary dark:text-accent font-medium underline"
                >Forgot password?</a
              >
            </div>
            <div class="mt-8">
              <button
                type="submit"
                class="btn btn-md btn-primary hover:btn-secondary dark:hover:btn-accent w-full before:content-none first-letter:uppercase"
              >
                Log In
              </button>
            </div>
          </form>

          <div>
            <p
              class="text-center text-tagline-2 text-secondary flex items-center justify-center gap-1 dark:text-accent font-normal"
            >
              Not registered yet?
              <a href="#" class="text-tagline-1 font-medium footer-link-v2">Create an Account</a>
            </p>
            <div class="py-8 text-center">
              <p class="text-tagline-2 font-normal text-secondary dark:text-accent">Or</p>
            </div>
            <div class="flex items-center justify-center gap-2">
              <button
                class="flex items-center justify-center gap-2 w-full bg-background-4 dark:bg-background-7 p-4 rounded-full cursor-pointer hover:-translate-y-1.5 transition-transform ease-in-out duration-500"
              >
                <span class="size-6 block">
                  <img src="/cache/images/icons/google.svg" alt="google" class="size-full" />
                </span>
              </button>
              <button
                class="flex items-center justify-center gap-2 w-full bg-background-4 dark:bg-background-7 p-4 rounded-full cursor-pointer hover:-translate-y-1.5 transition-transform ease-in-out duration-500"
              >
                <span class="size-6 block">
                  <img src="/cache/images/icons/facebook-v2.svg" alt="facebook" class="size-full" />
                </span>
              </button>
              <button
                class="flex items-center justify-center gap-2 w-full bg-background-4 dark:bg-background-7 p-4 rounded-full cursor-pointer hover:-translate-y-1.5 transition-transform ease-in-out duration-500"
              >
                <span class="size-6 block">
                  <img src="/cache/images/icons/apple.svg" alt="apple" class="size-full dark:invert" />
                </span>
              </button>
              <button
                class="flex items-center justify-center gap-2 w-full bg-background-4 dark:bg-background-7 p-4 rounded-full cursor-pointer hover:-translate-y-1.5 transition-transform ease-in-out duration-500"
              >
                <span class="size-6 block">
                  <img src="/cache/images/icons/microsoft.svg" alt="microsoft" class="size-full" />
                </span>
              </button>
            </div>
          </div>
        </div>
        <div data-ns-animate data-delay="0.2" data-direction="up" class="hidden lg:block">
          <figure class="max-w-[456px] w-full rounded-[20px] overflow-hidden">
            <img src="/cache/images/ns-img-374.jpg" alt="login-bg" class="size-full object-cover" />
          </figure>
        </div>
      </div>
    </div>
  </div>
</section>
