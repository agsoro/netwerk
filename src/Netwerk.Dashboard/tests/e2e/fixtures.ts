import { test as base, expect, type Page } from '@playwright/test';

export const USER_PROXY_URL = process.env.USER_PROXY_URL || 'http://localhost:5001';
export const ADMIN_PROXY_URL = process.env.ADMIN_PROXY_URL || 'http://localhost:5002';

export async function waitForAppReady(page: Page): Promise<void> {
  await expect(page.locator('aside')).toBeVisible({ timeout: 15_000 });
  await expect(page.locator('header')).toBeVisible();
}

export const test = base;
export { expect };
