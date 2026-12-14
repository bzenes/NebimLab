const assert = require('node:assert/strict');
const { chromium } = require('playwright-core');

async function verifyPanel() {
    const origin = new URL(process.argv[2]);
    assert.equal(origin.protocol, 'http:');
    assert.equal(origin.hostname, '127.0.0.1');

    const browser = await chromium.launch({
        executablePath: process.env.NebimLab_TestBrowserExecutable
    });

    try {
        const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
        page.setDefaultTimeout(10_000);
        const button = name => page.getByRole('button', { name, exact: true });
        const loginName = page.getByLabel('Kullanıcı adı', { exact: true });
        const orderStatus = page.locator('#detail-badge');

        await page.goto(new URL('/panel/', origin).href);
        await loginName.fill('BrowserAdmin');
        await page.getByLabel('Parola', { exact: true }).fill('Synthetic-browser-42');
        await button('Hesabı oluştur').click();

        await button('Yeni kategori').click();
        const category = page.getByRole('dialog', { name: 'Yeni kategori' });
        await category.getByLabel('Kategori adı').fill('Aydınlatma');
        await category.locator('button[type=submit]').click();
        await category.waitFor({ state: 'hidden' });

        await button('Yeni ürün').click();
        const product = page.getByRole('dialog', { name: 'Yeni ürün' });
        await product.locator('[name=name]').fill('Masa lambası');
        await product.locator('[name=barcode]').fill('BROWSER-FRESH');
        await product.locator('[name=price]').fill('10,25');
        await product.locator('[name=stockQuantity]').fill('0');
        await product.locator('[name=categoryId]').selectOption({ label: 'Aydınlatma' });
        await product.locator('button[type=submit]').click();
        await product.waitFor({ state: 'hidden' });

        await button('Masa lambası stok hareketleri').click();
        const stock = page.getByRole('dialog', { name: 'Stok hareketleri' });
        await stock.getByLabel('Miktar').fill('10');
        await stock.getByRole('button', { name: 'Hareketi kaydet' }).click();
        await stock.getByText(/Stok 10/).waitFor();
        await stock.getByRole('button', { name: 'Stok ekranını kapat' }).click();

        await page.goto(new URL('/panel/orders.html', origin).href);
        async function reserve(quantity) {
            await button('Yeni sipariş').click();
            await page.getByRole('button', { name: /Masa lambası · BROWSER-FRESH/ }).click();
            await page.getByLabel('Masa lambası miktarı').fill(String(quantity));
            await button('Stoğu rezerve et').click();
            await button('Rezervasyonu iptal et').waitFor();
        }

        await reserve(2);
        await button('Rezervasyonu iptal et').click();
        await button('İptali onayla').click();
        await orderStatus.getByText('İptal edildi').waitFor();

        await reserve(3);
        await button('Siparişi tamamla').click();
        await button('Tamamlamayı onayla').click();
        await orderStatus.getByText('Tamamlandı').waitFor();

        await page.setViewportSize({ width: 390, height: 844 });
        await page.goto(new URL('/panel/', origin).href);
        await page.getByRole('row', { name: /Masa lambası/ }).getByRole('cell', { name: '7', exact: true }).waitFor();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false);

        await page.getByRole('link', { name: 'Yönetim' }).click();
        await page.locator('#totals').getByText('7', { exact: true }).waitFor();
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false);
        const download = page.waitForEvent('download');
        await button('Stok listesi · Excel').click();
        assert.match((await download).suggestedFilename(), /\.xlsx$/);
        const pdf = await page.pdf({ format: 'A4', printBackground: true });
        assert.equal(pdf.subarray(0, 5).toString(), '%PDF-');
        await button('İzleme').click();
        await page.locator('#events tr').first().waitFor();
        await button('Kullanıcılar').click();
        await button('Kullanıcı ekle').click();
        await page.locator('#name').fill('NewViewer');
        await page.locator('#password').fill('Synthetic-account-12');
        await button('Kaydet').click();
        await page.getByText('NewViewer · ReadOnly').waitFor();
        await button('Kategoriler').click();
        await page.locator('#category-list').getByText('Aydınlatma').waitFor();
        await page.locator('#category-list button').first().click();
        await page.locator('#name').fill('Lambalar');
        await button('Kaydet').click();
        await page.locator('#category-list').getByText('Lambalar').waitFor();
        await page.goto(new URL('/panel/', origin).href);
        await button('Masa lambası ürününü düzenle').click();
        page.once('dialog', d => d.accept());
        await button('Arşivle').click();
        await page.getByText('Ürün arşivlendi.').waitFor();
        await button('Çıkış yap').click();
        await loginName.waitFor();
        const signedOut = await page.request.get(new URL('/api/orders', origin).href);
        assert.equal(signedOut.status(), 401);
    } finally {
        await browser.close();
    }
}

verifyPanel().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
