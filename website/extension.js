const indexUrl = new URL("extension-store.json", document.baseURI);
const repositoryUrl = document.querySelector("#repository-url");
repositoryUrl.value = indexUrl.href;

async function loadExtension() {
  const status = document.querySelector("#extension-status");
  try {
    const response = await fetch(indexUrl);
    if (response.status === 404) {
      status.textContent = "The extension repository will be available here after the first signed release.";
      return;
    }
    if (!response.ok) throw new Error("Extension repository is unavailable.");
    const store = await response.json();
    const extension = store.extensionList.extensions[0];
    document.querySelector("#add-mihon").href =
      `mihon://extension-store?url=${encodeURIComponent(indexUrl.href)}`;
    document.querySelector("#download-apk").href = extension.resources.apkUrl;
    status.textContent = `Yomi Server ${extension.versionName} for Mihon`;
    document.querySelector("#extension-downloads").hidden = false;
  } catch {
    status.textContent = "Could not load the extension repository. Reload the page to try again.";
  }
}

document.querySelector("#copy-url").addEventListener("click", async () => {
  const status = document.querySelector("#copy-status");
  try {
    await navigator.clipboard.writeText(repositoryUrl.value);
    status.textContent = "Repository URL copied.";
  } catch {
    repositoryUrl.select();
    status.textContent = "The repository URL is selected. Copy it to add it in Mihon.";
  }
});

loadExtension();
