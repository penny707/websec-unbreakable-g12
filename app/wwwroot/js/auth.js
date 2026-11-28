// Inloggen via Keycloak met OIDC: authorization code flow met PKCE (S256).
// Het access token blijft in het geheugen van keycloak-js, niet in localStorage.

import Keycloak from '../lib/keycloak-js/keycloak.js';

const keycloak = new Keycloak({
    url: location.origin + '/auth',
    realm: 'unbreakable',
    clientId: 'unbreakable-spa',
});

// Niet ingelogd? Dan stuurt keycloak-js de browser naar het loginscherm van Keycloak.
export async function login() {
    await keycloak.init({
        onLoad: 'login-required',
        pkceMethod: 'S256',
        checkLoginIframe: false,
        redirectUri: location.origin + '/',
    });
}

export function currentUser() {
    return keycloak.tokenParsed?.preferred_username;
}

// Vernieuw het token als het binnen 30 seconden verloopt.
export async function accessToken() {
    await keycloak.updateToken(30);
    return keycloak.token;
}

export function logout() {
    return keycloak.logout({ redirectUri: location.origin + '/' });
}
