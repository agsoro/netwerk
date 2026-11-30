import { test, expect, waitForAppReady } from './fixtures';

const PAGES = [
  { slug: '', name: 'home' },
  { slug: 'devices', name: 'devices' },
  { slug: 'vlans', name: 'vlans' },
  { slug: 'tests', name: 'tests' },
  { slug: 'topology', name: 'topology' },
  { slug: 'backups', name: 'backups' },
  { slug: 'dashboards', name: 'dashboards' },
  { slug: 'alarms', name: 'alarms' },
  { slug: 'logs', name: 'logs' },
  { slug: 'heartbeat', name: 'heartbeat' },
  { slug: 'config', name: 'config' }
];

test.describe('Netwerk UI Visual Audit', () => {
  for (const p of PAGES) {
    test(`renders /ntwk/${p.slug} cleanly without console errors`, async ({ page }) => {
      const errors: string[] = [];
      page.on('pageerror', (err) => errors.push(err.message));

      await page.goto(`/ntwk/${p.slug}`);
      await waitForAppReady(page);

      const mask = p.name === 'logs' ? [page.locator('[data-testid="log-container"]')] : [];
      await page.screenshot({
        path: `test-results/audit-${p.name}.png`,
        fullPage: true,
        mask
      });

      expect(errors).toEqual([]);
    });
  }
});
