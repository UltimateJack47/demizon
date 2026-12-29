// Called by PasswordChangeSignIn.cs. A real form post, because only a page request can store the HttpOnly cookie.
window.demizonSignInAgain = (login, password, rememberMe) => {
    const form = document.createElement('form');
    form.method = 'post';
    form.action = '/ProcessLogin';

    const fields = { Login: login, Password: password, PasswordChanged: 'true' };
    if (rememberMe) fields.RememberMe = 'true';

    for (const [name, value] of Object.entries(fields)) {
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = name;
        input.value = value;
        form.appendChild(input);
    }

    document.body.appendChild(form);
    form.submit();
};
