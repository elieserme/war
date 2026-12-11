(() => {
  const MESSAGES = {
    "pt-br": {
      sending: "Enviando...",
      success: (n) =>
        n > 0
          ? `Mensagem enviada! Protocolo #${n}. Responderemos em breve pelo e-mail informado.`
          : "Mensagem enviada! Responderemos em breve pelo e-mail informado.",
      rateLimit: "Muitas tentativas em sequência. Aguarde um minuto e tente novamente.",
      error: "Não foi possível enviar sua mensagem agora. Tente novamente em instantes.",
    },
    en: {
      sending: "Sending...",
      success: (n) =>
        n > 0
          ? `Message sent! Reference #${n}. Our team will reply to your email shortly.`
          : "Message sent! Our team will reply to your email shortly.",
      rateLimit: "Too many requests. Please wait a minute and try again.",
      error: "Could not send your message right now. Please try again in a moment.",
    },
    es: {
      sending: "Enviando...",
      success: (n) =>
        n > 0
          ? `¡Mensaje enviado! Protocolo #${n}. Nuestro equipo responderá pronto a tu correo.`
          : "¡Mensaje enviado! Nuestro equipo responderá pronto a tu correo.",
      rateLimit: "Demasiados intentos seguidos. Espera un minuto e inténtalo de nuevo.",
      error: "No pudimos enviar tu mensaje ahora. Inténtalo nuevamente en unos instantes.",
    },
  };

  function getLocale(form) {
    const raw = (form.dataset.locale || document.documentElement.lang || "pt-br").toLowerCase();
    if (raw.startsWith("pt")) return "pt-br";
    if (raw.startsWith("es")) return "es";
    if (raw.startsWith("en")) return "en";
    return "pt-br";
  }

  function setFeedback(el, kind, text) {
    if (!el) return;
    el.textContent = text;
    el.classList.remove("hidden");
    el.style.borderColor = kind === "ok" ? "#2e7d32" : "#c62828";
    el.style.backgroundColor = kind === "ok" ? "rgba(46, 125, 50, 0.1)" : "rgba(198, 40, 40, 0.1)";
    el.style.color = kind === "ok" ? "#1b5e20" : "#b71c1c";
    if (document.documentElement.classList.contains("dark")) {
      el.style.color = kind === "ok" ? "#a5d6a7" : "#ef9a9a";
    }
  }

  function problemText(problem, fallback) {
    if (!problem || typeof problem !== "object") return fallback;
    if (problem.errors && typeof problem.errors === "object") {
      for (const list of Object.values(problem.errors)) {
        if (Array.isArray(list) && list[0]) return String(list[0]);
      }
    }
    return problem.detail || problem.title || fallback;
  }

  document.querySelectorAll("form[data-contact-form]").forEach((form) => {
    const submitBtn = form.querySelector('button[type="submit"]');
    const feedback = form.querySelector("[data-contact-feedback]");
    const locale = getLocale(form);
    const copy = MESSAGES[locale] || MESSAGES["pt-br"];
    const originalLabel = submitBtn ? submitBtn.textContent : "";

    form.addEventListener("submit", async (event) => {
      event.preventDefault();
      if (!form.reportValidity()) return;

      const data = new FormData(form);
      const payload = {
        name: String(data.get("fullname") || "").trim(),
        phone: String(data.get("number") || "").trim(),
        email: String(data.get("email") || "").trim(),
        // Forms without a subject field (home, FAQ, support) send a fixed one from data-subject.
        subject: String(data.get("subject") || form.dataset.subject || "").trim(),
        message: String(data.get("message") || "").trim(),
        locale,
        website: String(data.get("website") || ""),
      };

      if (feedback) feedback.classList.add("hidden");
      if (submitBtn) {
        submitBtn.disabled = true;
        submitBtn.textContent = copy.sending;
      }

      try {
        const res = await fetch(form.action, {
          method: "POST",
          headers: { "Content-Type": "application/json", Accept: "application/json" },
          body: JSON.stringify(payload),
        });
        const body = await res.json().catch(() => null);
        if (!res.ok) {
          const msg = res.status === 429 ? copy.rateLimit : problemText(body, copy.error);
          setFeedback(feedback, "err", msg);
          return;
        }
        form.reset();
        const number = body && typeof body.number === "number" ? body.number : 0;
        setFeedback(feedback, "ok", copy.success(number));
      } catch {
        setFeedback(feedback, "err", copy.error);
      } finally {
        if (submitBtn) {
          submitBtn.disabled = false;
          submitBtn.textContent = originalLabel;
        }
      }
    });
  });
})();
