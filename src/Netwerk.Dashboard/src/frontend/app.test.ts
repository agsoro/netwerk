import { describe, expect, it } from 'vitest';
import { getLocale, setLocale, t } from './i18n';
import { decodeCidrSlug, encodeCidrSlug, hrefFor, parseRoute } from './router';
import { UserIdentitySchema } from './types';

describe('Netwerk frontend utilities', () => {
  it('translates navigation labels in en and de', () => {
    setLocale('en');
    expect(getLocale()).toBe('en');
    expect(t('nav.locations')).toBe('Locations');
    expect(t('nav.interfaces')).toBe('Interfaces');
    expect(t('nav.vlans')).toBe('VLANs');
    expect(t('nav.networks')).toBe('Networks & IPs');
    expect(t('nav.tests')).toBe('Network Tests');

    setLocale('de');
    expect(t('nav.locations')).toBe('Standorte');
    expect(t('nav.devices')).toBe('Geräte');
    expect(t('nav.tests')).toBe('Netzwerktests');
    setLocale('en');
  });

  it('parses and builds speaking hierarchy URLs', () => {
    const devRoute = parseRoute(hrefFor.device('dev-1', 'interfaces'), '?tab=interfaces');
    expect(devRoute.page).toBe('devices');
    expect(devRoute.modal).toEqual({ kind: 'device', deviceId: 'dev-1', tab: 'interfaces' });

    const ifRoute = parseRoute(hrefFor.interface('dev-1', 'sfp-sfpplus1'));
    expect(ifRoute.modal).toEqual({ kind: 'interface', deviceId: 'dev-1', interfaceName: 'sfp-sfpplus1' });

    const vlanRoute = parseRoute(hrefFor.vlan(20));
    expect(vlanRoute.page).toBe('vlans');
    expect(vlanRoute.modal).toEqual({ kind: 'vlan', vlanId: 20 });

    const slug = encodeCidrSlug('10.0.20.0/24');
    expect(decodeCidrSlug(slug)).toBe('10.0.20.0/24');
    const netRoute = parseRoute(hrefFor.network('10.0.20.0/24'));
    expect(netRoute.modal).toEqual({ kind: 'network', cidr: '10.0.20.0/24' });

    const ipRoute = parseRoute(hrefFor.ip('10.0.20.42/24'));
    expect(ipRoute.modal).toEqual({ kind: 'ip', ip: '10.0.20.42' });

    const locRoute = parseRoute(hrefFor.location('Lab-HQ'));
    expect(locRoute.page).toBe('locations');
    expect(locRoute.site).toBe('Lab-HQ');
  });

  it('parses UserIdentity payload with default modules', () => {
    const parsed = UserIdentitySchema.parse({
      user: 'admin',
      name: 'Admin User',
      groups: ['admins'],
      permissions: { canEditConfig: true },
      modules: { vlans: true, tests: true }
    });
    expect(parsed.user).toBe('admin');
    expect(parsed.modules.vlans).toBe(true);
    expect(parsed.modules.terminal).toBe(false);
  });
});
