# ModVault — Zırh Ocağı

> **C# / .NET 10** ve **SQLite** ile geliştirilmiş çevrimdışı, hesap gerektirmeyen oyun mod yöneticisi — Zip Slip korumalı arşiv açma, belirleyici yükleme sırası, dosya çakışması denetçisi, bağımlılık kontrolü, SHA-256 vanilla yedekleme ve tek tıkla geri yükleme.

English documentation: [README.md](README.md)

![ModVault Koyu Arayüz (EN)](docs/screenshots/modvault-dark-en.png)

## Özellikler
- **Güvenli Arşiv Açma:** Zip Slip (`../`), kök dizin yolları, ayrılmış Windows adları ve zip bombalarını tek bayt yazmadan engeller.
- **Yükleme Sırası ve Çakışma Denetçisi:** Çakışan tüm dosya yollarını ve yüksek önceliğe göre kazanan modu açıkça listeler.
- **Bağımlılık Kontrolü:** Eksik `requires` bağımlılıklarını ve `conflicts_with` uyumsuzluklarını uyarır.
- **Vanilla Koruma ve Geri Yükleme:** Üzerine yazılmadan önce özgün oyun dosyalarını SHA-256 ile yedekler; tek tıkla vanilla duruma döner.
- **Yalnızca Manifest Paylaşımı (`.mvprofile.json`):** Telifli mod dosyalarını dağıtmadan yükleme sırası paylaşımı.

![ModVault Açık Arayüz (TR)](docs/screenshots/modvault-light-tr.png)

## Hızlı Başlangıç
```powershell
dotnet test ModVault.sln -c Release
dotnet run --project src/ModVault.App/ModVault.App.csproj -- --port 43250 --seed-sample
```

## Lisans
[MIT](LICENSE)
