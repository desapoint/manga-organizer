# Yomi Server extension for Mihon

This extension adds the published Yomifold Server library to Mihon. It uses the same `/api/yomi/v1` catalog, covers, and ordered archive pages as the built-in source in Yomifold Android. Mihon handles page layout, downloads, bookmarks, and local reading progress.

## Test on Android

1. Use a Yomifold Server build with **Settings → Mihon reading access**. Create a reader token and copy it while it is visible.
2. Open the [Yomifold download page](https://desapoint.github.io/yomifold-server/) on Android and choose **Add repository to Mihon**. Confirm in stock Mihon, then install **Yomi Server** under Extensions. The page also offers the repository URL for manual entry and a signed APK download.
3. Open the **Yomi Server** source settings and enter the server address and reader token. For example, use `http://192.168.1.10:8787` on the local network. Use an HTTPS server URL for remote access.
4. Browse the published library, try Search and Latest, and open a chapter or volume. The server sends the archive cover as page 1 and counts it once. Mihon stores local reading progress.

Yomifold Android uses its built-in source when the APK is also installed. You can test both apps on the same phone. To disconnect Mihon, revoke the reader token in the server settings.

## Build

Use JDK 21, Gradle 9.9.3, and Android SDK platform `android-37.2`.

```sh
gradle -p extensions/mihon assembleDebug lintRelease
```

The debug APK is in `extensions/mihon/build/outputs/apk/debug/`. The build uses Keiyoushi's pinned extension API stubs as a compile-only dependency. In an environment that cannot reach JitPack, `-PmihonApiJar=/path/to/mihon-api.jar` accepts a compile-only jar built from the same stub revision `42255ee5fa96d9425697b7c143587483207308d1`.

## Sign the first build

Create a separate RSA key for the extension in a PKCS#12 keystore. Run this from a directory outside the checkout.

```sh
keytool -genkeypair -v -keystore yomifold-mihon.p12 -storetype PKCS12 -alias yomifold-mihon -keyalg RSA -keysize 3072 -validity 10000
```

If you already generated a JKS key, keep that file as a backup and import the existing key into a new file. Use the current JKS key password when prompted for the new PKCS#12 password. Replace `yomifold-mihon` in the command if you chose another alias. This preserves the signing certificate used for APK updates.

```sh
keytool -importkeystore -srckeystore yomifold-mihon.jks -srcstoretype JKS -srcalias yomifold-mihon -destkeystore yomifold-mihon.p12 -deststoretype PKCS12
```

Keep a backup of the keystore and its passwords. In `yomifold-server` under **Settings → Secrets and variables → Actions**, create these repository secrets.

| Secret | Value |
| --- | --- |
| `MIHON_EXTENSION_SIGNING_KEY` | Base64 of the keystore file |
| `MIHON_EXTENSION_KEYSTORE_PASSWORD` | Keystore password |
| `MIHON_EXTENSION_KEY_ALIAS` | `yomifold-mihon`, or the alias you chose |
| `MIHON_EXTENSION_KEY_PASSWORD` | Same as the keystore password for a key generated or imported above |

In PowerShell, copy the encoded keystore directly to the clipboard.

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path .\yomifold-mihon.p12).Path)) | Set-Clipboard
```

After migrating from JKS, replace `MIHON_EXTENSION_SIGNING_KEY` with the Base64 of the new file. Keep the same alias and key password. Update `MIHON_EXTENSION_KEYSTORE_PASSWORD` if the original JKS store password differed from the key password.

Run **Actions → Mihon extension → Run workflow** to produce the `yomifold-mihon-signed` artifact, which contains the APK and a SHA-256 checksum. Use the same extension key for APKs that should upgrade each other. To switch from a debug APK to a release signed with a different key, uninstall the debug extension APK first.

## Distribution

Run the workflow on `main` with **Publish the signed extension and refresh GitHub Pages** enabled to update the public Yomifold extension repository. Increase both `versionCode` and `versionName` for an update. A published extension has a dedicated `mihon-<version>` prerelease, its checksum and catalogue, and a link from GitHub Pages. Standalone downloads and the extension repository use the same signed APK.
