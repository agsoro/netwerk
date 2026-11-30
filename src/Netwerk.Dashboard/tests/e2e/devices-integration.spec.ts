import { test, expect, USER_PROXY_URL, ADMIN_PROXY_URL, waitForAppReady } from './fixtures';

test.describe('Netwerk Devices, VLANs, Tests & RBAC Integration', () => {
  test('admin sees seeded MikroTik simulators, VLAN matrix, and config page', async ({ page }) => {
    await page.goto(`${ADMIN_PROXY_URL}/ntwk/devices`);
    await waitForAppReady(page);

    await expect(page.getByText('CRS326-Core')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('RB5009-Edge')).toBeVisible();

    await page.goto(`${ADMIN_PROXY_URL}/ntwk/vlans`);
    await expect(page.getByText('VLAN 10')).toBeVisible({ timeout: 15_000 });

    await page.goto(`${ADMIN_PROXY_URL}/ntwk/config`);
    await expect(page.getByText('Encrypted Credential Profiles')).toBeVisible();
  });

  test('read-only user cannot access admin config API or add devices', async ({ page, request }) => {
    const res = await request.get(`${USER_PROXY_URL}/ntwk/api/config`);
    expect(res.status()).toBe(403);

    await page.goto(`${USER_PROXY_URL}/ntwk/devices`);
    await waitForAppReady(page);
    await expect(page.getByRole('button', { name: '+ Add Device' })).toHaveCount(0);
  });
});
