export const authProvider = {
    async login({ username, password }: { username: string; password: string })  {
        let email = username;
        const request = new Request(import.meta.env.VITE_SIMPLE_REST_URL + '/auth/signin', {
            method: 'POST',
            body: JSON.stringify({ email, password }),
            headers: new Headers({ 'Content-Type': 'application/json' }),
        });
        let response;
        try {
            response = await fetch(request);
        } catch (_error) {
            throw new Error('Network error');
        }
        if (response.status < 200 || response.status >= 300) {
            throw new Error(response.statusText);
        }
        const auth = await response.json();
        localStorage.setItem('auth', auth.token);
        localStorage.setItem('username', email);
    },
    async checkError(error: { status?: number }) {
        const status = error.status;
        if (status === 401 || status === 403) {
            localStorage.removeItem('auth');
            localStorage.removeItem('username');
            throw new Error('Session expired');
        }
        // other error codes (404, 500, etc): no need to log out
    },
    async checkAuth() {
        if (!localStorage.getItem('auth')) {
            throw new Error('Not authenticated');
        }
    },
    async logout() {
        localStorage.removeItem('auth');
        localStorage.removeItem('username');
    },
    async getIdentity() {
        const username = localStorage.getItem('username');
        return { id: username, fullName: username };
    },
};