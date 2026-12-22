'use strict';

const $ = id => document.getElementById(id);
let csrfToken = '', packages = [], current, editing, previewRevision = 0;

function element(tag, text, className = '') {
    const node = document.createElement(tag);
    node.textContent = text;
    node.className = className;
    return node;
}

async function request(path, method = 'GET', body) {
    const headers = {};
    if (method !== 'GET') headers['X-CSRF-Token'] = csrfToken;
    if (body) headers['Content-Type'] = 'application/json';
    const response = await fetch('/api/admin/' + path, {
        method, headers, body: JSON.stringify(body), redirect: 'error', cache: 'no-store'
    });
    if (response.status === 401) location.replace(location.pathname);
    if (!response.ok) {
        const messages = {
            400: 'Проверьте поля формы.',
            401: 'Сеанс завершён. Войдите снова.',
            403: 'Доступ запрещён. Обновите страницу и проверьте роль.',
            404: 'Проект или пакет не найден. Проверьте ID и доступ.',
            409: 'Маркер уже занят или зарезервирован в конфигурации.',
            502: 'GitLab недоступен. Повторите запрос позже.'
        };
        throw new Error(messages[response.status] || 'Ошибка сервиса (' + response.status + ')');
    }
    if (response.status !== 204) return response.json();
}

const projectNames = new Map();
let selectedProject, lookupTimer, lookupRevision = 0;
const projectLabel = id => projectNames.get(id) || 'Проект #' + id;

async function loadNames() {
    const ids = [...new Set(packages.map(p => p.projectId))].filter(id => !projectNames.has(id));
    // Не блокируем вход и ограничиваем число одновременных запросов к GitLab.
    async function worker() {
        while (ids.length) {
            const id = ids.pop();
            try {
                const project = await request('projects/' + id);
                if (!project?.nameWithNamespace) continue;
                projectNames.set(id, project.nameWithNamespace);
                if (selectedProject === id) $('projectSearch').value = projectLabel(id);
                render();
            } catch {
                // Если проект недоступен, оставляем его ID и возможность настроить пакеты.
            }
        }
    }
    await Promise.all(Array.from({ length: Math.min(ids.length, 4) }, worker));
}

function selectProject(id, name) {
    clearTimeout(lookupTimer);
    lookupRevision++;
    selectedProject = id;
    if (name) projectNames.set(id, name);
    $('projectSearch').value = id ? projectLabel(id) : '';
    $('projectSearch').setCustomValidity('');
    $('matches').replaceChildren();
    clearPreview();
}

function option(label, action) {
    const button = element('button', label);
    button.type = 'button';
    button.onclick = action;
    $('matches').append(button);
    return button;
}

async function lookup(query, revision, page = 1) {
    const list = $('matches');
    const pending = element('p', 'Поиск в GitLab…');
    list.append(pending);
    try {
        const items = await request('projects?search=' + encodeURIComponent(query) + '&page=' + page);
        if (revision !== lookupRevision) return;
        pending.remove();
        if (!items.length) list.append(element('p', page === 1 ? 'Проекты не найдены' : 'Больше результатов нет'));
        for (const item of items) {
            option(item.nameWithNamespace, () => selectProject(item.id, item.nameWithNamespace));
        }
        if (items.length === 20) {
            const more = option('Показать ещё', () => {
                more.remove();
                lookup(query, revision, page + 1);
            });
        }
    } catch (error) {
        if (revision === lookupRevision) pending.textContent = error.message;
    }
}

$('projectSearch').oninput = () => {
    const query = $('projectSearch').value.trim();
    const revision = ++lookupRevision;
    clearTimeout(lookupTimer);
    selectedProject = undefined;
    clearPreview();
    $('matches').replaceChildren();
    $('projectSearch').setCustomValidity('Выберите проект из списка');
    if (!query) return;
    if (/^[1-9][0-9]*$/.test(query) && Number(query) <= 2147483647)
        option('Использовать ID ' + query, () => selectProject(Number(query)));
    lookupTimer = setTimeout(() => lookup(query, revision), 300);
};

function render() {
    const query = $('search').value.toLowerCase().trim();
    const ids = [...new Set(packages.filter(p =>
        [p.projectId, projectLabel(p.projectId), p.name, p.asset, ...p.markers].join(' ').toLowerCase().includes(query)
    ).map(p => p.projectId))];
    if (!ids.includes(current)) current = ids[0];
    $('projects').replaceChildren();
    $('packages').replaceChildren();
    $('title').textContent = current ? projectLabel(current) : 'Проекты не найдены';
    $('add').hidden = !current;
    for (const id of ids) {
        const button = element('button', projectLabel(id), id === current ? 'active' : '');
        button.onclick = () => { current = id; render(); };
        $('projects').append(button);
    }
    for (const pkg of packages.filter(p => p.projectId === current)) {
        const row = element('div', '', 'row');
        const info = element('div', '');
        info.append(element('strong', pkg.name), element('p', (pkg.asset || 'Первая ссылка') +
            (pkg.managed ? ' · Админка' : ' · Конфигурация')));
        const markers = element('div', '', 'markers');
        for (const marker of pkg.markers) markers.append(element('code', marker));
        info.append(markers);
        const button = element('button', 'Настроить');
        button.onclick = () => openEditor(pkg);
        row.append(info, element('span', pkg.enabled ? 'Включён' : 'Отключён', pkg.enabled ? 'live' : 'off'), button);
        $('packages').append(row);
    }
}

async function refresh() {
    packages = await request('packages');
    render();
    loadNames();
}

$('signIn').onclick = () => location.assign('/auth/login');

async function startSession() {
    try {
        const response = await fetch('/auth/session', { cache: 'no-store', redirect: 'error' });
        if (!response.ok) throw new Error('Не удалось проверить сеанс.');
        const session = await response.json();
        if (!session.enabled) {
            $('status').textContent = 'Для входа настройте Keycloak на сервере.';
            return;
        }
        if (!session.authenticated) {
            $('status').textContent = new URLSearchParams(location.search).get('login') === 'failed'
                ? 'Не удалось войти. Повторите попытку.'
                : 'Используйте учётную запись администратора.';
            $('signIn').hidden = false;
            return;
        }
        csrfToken = $('csrf').value = session.token;
        $('logout').hidden = false;
        if (!session.admin) {
            $('status').textContent = 'Нужна роль updater-admin. Выйдите, чтобы сменить аккаунт.';
            return;
        }
        await refresh();
        $('login').hidden = true;
        $('workspace').hidden = false;
    } catch (error) {
        $('status').textContent = error.message;
    }
}

window.addEventListener('pageshow', event => { if (event.persisted) location.reload(); });
startSession();
$('search').oninput = render;
$('create').onclick = () => openEditor(null, true);
$('add').onclick = () => openEditor(null);
$('close').onclick = () => $('editor').close();
function clearPreview() {
    previewRevision++;
    $('releases').replaceChildren();
}

function openEditor(pkg, newProject = false) {
    editing = pkg;
    $('heading').textContent = pkg ? 'Настройки пакета' : newProject ? 'Проект и первый пакет' : 'Новый пакет';
    $('projectSearch').readOnly = !newProject;
    selectProject(newProject ? undefined : current);
    $('name').value = pkg?.name ?? '';
    $('markers').value = pkg?.markers.join(', ') ?? '';
    $('asset').value = pkg?.asset ?? '';
    $('enabled').checked = pkg?.enabled ?? true;
    $('remove').hidden = !pkg;
    $('remove').textContent = pkg?.managed ? 'Удалить' : 'Сбросить настройки';
    $('problem').textContent = '';
    clearPreview();
    $('editor').showModal();
}

$('asset').oninput = clearPreview;
$('preview').onclick = async () => {
    if (!$('projectSearch').reportValidity()) return;
    const revision = ++previewRevision;
    $('releases').textContent = 'Загрузка…';
    try {
        const items = await request('projects/' + selectedProject +
            '/releases?asset=' + encodeURIComponent($('asset').value.trim()));
        if (revision !== previewRevision) return;
        $('releases').textContent = items.length ? '' : 'Релизов нет';
        for (const item of items) {
            const row = element('div', '', 'row');
            row.append(element('b', item.version), element('span', item.file || item.name || 'Нет подходящей ссылки'));
            $('releases').append(row);
        }
    } catch (error) {
        if (revision === previewRevision) $('releases').textContent = error.message;
    }
};

async function change(remove) {
    const id = editing?.id;
    const projectId = selectedProject;
    const markers = $('markers').value.split(',').map(m => m.trim());
    if (!remove) {
        if (markers.some(m => !/^[!-~]{1,128}$/.test(m))) {
            $('problem').textContent = 'Каждый маркер должен содержать от 1 до 128 символов ASCII без пробелов.';
            return;
        }
        if (new Set(markers).size !== markers.length) {
            $('problem').textContent = 'Маркеры не должны повторяться.';
            return;
        }
        const removed = editing?.markers.filter(m => !markers.includes(m));
        if (removed?.length && !confirm('Клиенты с этими маркерами перестанут получать обновления: ' +
            removed.join(', ') + '. Сохранить изменения?')) return;
    }
    const edit = { projectId, markers, name: $('name').value.trim(), asset: $('asset').value.trim(), enabled: $('enabled').checked };
    $('save').disabled = $('remove').disabled = $('close').disabled = true;
    $('problem').textContent = '';
    try {
        await request(id ? 'packages/' + id : 'packages',
            remove ? 'DELETE' : id ? 'PUT' : 'POST', remove ? undefined : edit);
        $('editor').close();
        current = projectId;
        $('search').value = $('error').textContent = '';
        await refresh();
    } catch (error) {
        $($('editor').open ? 'problem' : 'error').textContent = error.message;
    } finally {
        $('save').disabled = $('remove').disabled = $('close').disabled = false;
    }
}

$('editor').oncancel = event => { if ($('save').disabled) event.preventDefault(); };
$('edit').onsubmit = event => { event.preventDefault(); if (!$('save').disabled) change(false); };
$('remove').onclick = () => {
    if (confirm(editing.managed ? 'Удалить пакет и отключить все его маркеры?' :
        'Восстановить исходные маркеры, название и маску из конфигурации и включить пакет?')) change(true);
};
