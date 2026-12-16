# Koto Tea & Craft — Multi-Page Storefront (`examples/site`)

Standard Lyn C# storefront showcase built 100% in `.lyncs` + C# with zero custom JavaScript.

## Run Locally

```bash
./bin/lyncs serve examples/site --admin --port 8085
./bin/lyncs list examples/site
```

- **Storefront:** http://127.0.0.1:8085/
- **Catalog:** http://127.0.0.1:8085/products (`?cat=tea`, `?sort=price-asc`, `?q=matcha`)
- **Product Detail:** http://127.0.0.1:8085/products/green-tea (and `/products/tea` redirects to `/products/green-tea`)
- **Static 0-Byte JS Page:** http://127.0.0.1:8085/about
- **Custom 404:** http://127.0.0.1:8085/nowhere
- **Lyn Studio:** http://127.0.0.1:8085/_lyn/studio
- **Admin Console:** http://127.0.0.1:8085/_lyn/admin
