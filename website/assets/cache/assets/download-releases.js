(() => {
  const links = document.querySelectorAll("a[data-release]");
  if (!links.length) return;

  const MESSAGES = {
    "pt-br": { soon: "Em breve", version: "Versão " },
    en: { soon: "Coming soon", version: "Version " },
    es: { soon: "Próximamente", version: "Versión " },
  };

  function getLocale() {
    const raw = (document.documentElement.lang || "en").toLowerCase();
    if (raw.startsWith("pt")) return "pt-br";
    if (raw.startsWith("es")) return "es";
    if (raw.startsWith("en")) return "en";
    return "en";
  }

  const copy = MESSAGES[getLocale()] || MESSAGES.en;
  const cache = new Map();

  function fetchRelease(repo) {
    if (!cache.has(repo)) {
      cache.set(
        repo,
        fetch(`https://api.github.com/repos/${repo}/releases/latest`, {
          headers: { Accept: "application/vnd.github+json" },
        }).then(async (response) => {
          if (response.status === 404) return { status: 404, data: null };
          if (!response.ok) return { status: response.status, data: null };
          return { status: 200, data: await response.json() };
        })
      );
    }
    return cache.get(repo);
  }

  // Each link goes to the latest release on GitHub; when its file is there, straight to the file,
  // with the version beside the name. Without the API (offline, its limit), the release page stays.
  links.forEach(async (link) => {
    const repo = link.dataset.release;
    const version =
      link.closest("[data-ns-animate]")?.querySelector("[data-release-version]") ||
      document.querySelector(`[data-release-version="${repo}"]`);
    try {
      const { status, data: release } = await fetchRelease(repo);
      if (status === 404) {
        if (version) version.textContent = copy.soon;
        return;
      }
      if (!release) return;
      const asset = (release.assets || []).find((a) => new RegExp(link.dataset.asset).test(a.name));
      if (!asset) {
        if (version && "soon" in link.dataset) version.textContent = copy.soon;
        return;
      }
      link.href = asset.browser_download_url;
      if (version) {
        version.textContent =
          copy.version +
          release.tag_name.replace(/^v/, "") +
          (asset.size >= 1048576 ? " · " + (asset.size / 1048576).toFixed(0) + " MB" : "");
      }
    } catch {
      // keep the GitHub release page link as fallback
    }
  });
})();
