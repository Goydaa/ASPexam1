var builder = WebApplication.CreateBuilder(args);
// Создаём "строитель" приложения: он настраивает сервисы, конфигурацию и веб-сервер Kestrel.

builder.Services.AddEndpointsApiExplorer();
// Регистрируем сервис, который "видит" все Minimal API эндпоинты. Без него Swagger не узнает о маршрутах.

builder.Services.AddSwaggerGen();
// Регистрируем генератор OpenAPI-документа (описание API в формате JSON).

var app = builder.Build();
// Собираем приложение из настроенного builder. После этой строки сервисы менять нельзя.

app.UseSwagger();
// Middleware, который отдаёт OpenAPI-документ по адресу /swagger/v1/swagger.json.

app.UseSwaggerUI();
// Middleware, который отдаёт веб-страницу /swagger, где можно вызывать эндпоинты кнопками.

// ---------- Сайт из папки wwwroot ----------
app.UseDefaultFiles();
// Если открыт адрес "/", сервер сам подставит файл index.html из папки wwwroot.
// Важно: стоит ДО UseStaticFiles, иначе подстановка не сработает.

app.UseStaticFiles();
// Разрешает отдавать файлы из папки wwwroot (html, css, js) как есть.
// Благодаря этому проект запускается как настоящий сайт, а не только как Swagger.

// ---------- Хранилище ----------
var notes = new Dictionary<Guid, Note>();
// In-memory хранилище: ключ - Id заметки, значение - сама заметка.
// Словарь даёт быстрый поиск по Id. Данные пропадут при перезапуске (БД по условию нет).

var locker = new object();
// Объект-замок. Запросы приходят параллельно, а Dictionary не потокобезопасен,
// поэтому доступ к нему оборачиваем в lock.

// ---------- GET /notes ----------
app.MapGet("/notes", (bool? pinned) =>
// Регистрируем GET /notes. Параметр pinned берётся из строки запроса ?pinned=true.
// bool? (nullable) - параметр необязательный: если не передан, будет null.
{
    lock (locker)
    // Блокируем доступ других потоков, пока читаем словарь.
    {
        IEnumerable<Note> result = notes.Values;
        // Берём все заметки (только значения словаря) как последовательность.

        if (pinned.HasValue)
        // Если фильтр передан (не null)...
            result = result.Where(n => n.IsPinned == pinned.Value);
            // ...оставляем только заметки, у которых IsPinned совпадает с фильтром.

        return Results.Ok(result.OrderBy(n => n.CreatedAt).ToList());
        // Сортируем по дате создания, превращаем в список (чтобы вычислить внутри lock)
        // и возвращаем 200 OK с JSON-массивом.
    }
});

// ---------- GET /notes/{id} ----------
app.MapGet("/notes/{id:guid}", (Guid id) =>
// {id:guid} - ограничение маршрута: принимает только валидный Guid. Значение попадает в параметр id.
{
    lock (locker)
    {
        return notes.TryGetValue(id, out var note)
        // TryGetValue ищет заметку; если нашёл - вернёт true и положит её в note.
            ? Results.Ok(note)
            // Нашли - 200 OK и заметка.
            : Results.NotFound();
            // Не нашли - 404 Not Found.
    }
});

// ---------- POST /notes ----------
app.MapPost("/notes", (NoteRequest request) =>
// POST /notes. Параметр request автоматически собирается из JSON-тела запроса (model binding).
{
    var error = Validate(request);
    // Проверяем входные данные. Вернёт текст ошибки или null, если всё хорошо.

    if (error is not null)
        return Results.BadRequest(new { error });
        // Невалидно - 400 Bad Request с JSON вида {"error": "описание"}.

    var note = new Note(
        Guid.NewGuid(),
        // Id генерирует сервер, а не клиент - так надёжнее.
        request.Title!.Trim(),
        // Title точно не null после валидации (знак !), убираем лишние пробелы по краям.
        request.Content ?? "",
        // Если Content не передали - подставляем пустую строку.
        DateTime.UtcNow,
        // Время создания ставит сервер, в UTC (не зависит от часового пояса).
        request.IsPinned);
        // Закреплена ли заметка - берём из запроса (по умолчанию false).

    lock (locker)
        notes[note.Id] = note;
        // Сохраняем в словарь под её Id.

    return Results.Created($"/notes/{note.Id}", note);
    // 201 Created + заголовок Location со ссылкой на новую заметку + сама заметка в теле.
});

// ---------- PUT /notes/{id} ----------
app.MapPut("/notes/{id:guid}", (Guid id, NoteRequest request) =>
// PUT /notes/{id}. id берётся из URL, request - из тела JSON.
{
    var error = Validate(request);
    // Валидируем новые данные.

    if (error is not null)
        return Results.BadRequest(new { error });
        // Невалидно - 400 с описанием.

    lock (locker)
    {
        if (!notes.TryGetValue(id, out var existing))
            return Results.NotFound();
            // Заметки с таким Id нет - 404.

        var updated = existing with
        // with создаёт копию record с изменёнными полями (record неизменяемый).
        {
            Title = request.Title!.Trim(),
            // Новый заголовок.
            Content = request.Content ?? "",
            // Новое содержимое.
            IsPinned = request.IsPinned
            // Новое значение закрепления. Id и CreatedAt остаются прежними - их менять нельзя.
        };

        notes[id] = updated;
        // Заменяем старую заметку новой в словаре.

        return Results.Ok(updated);
        // 200 OK и обновлённая заметка.
    }
});

// ---------- DELETE /notes/{id} ----------
app.MapDelete("/notes/{id:guid}", (Guid id) =>
// DELETE /notes/{id}.
{
    lock (locker)
    {
        return notes.Remove(id)
        // Remove возвращает true, если элемент существовал и был удалён.
            ? Results.NoContent()
            // Удалили - 204 No Content (успех, тела ответа нет).
            : Results.NotFound();
            // Не было такой заметки - 404.
    }
});

app.Run();
// Запускаем веб-сервер и начинаем слушать запросы. Строка блокирует поток, пока приложение работает.

// ---------- Валидация ----------
static string? Validate(NoteRequest r)
// Статическая функция: возвращает строку с ошибкой или null, если всё в порядке.
{
    if (string.IsNullOrWhiteSpace(r.Title))
        return "Title is required and must not be empty.";
        // Title обязателен: null, "" и "   " - всё это ошибка.

    if (r.Title.Trim().Length > 100)
        return "Title must be at most 100 characters.";
        // По условию Title <= 100 символов.

    return null;
    // Ошибок нет.
}

// ---------- Модели (должны быть ПОСЛЕ top-level кода) ----------
record Note(Guid Id, string Title, string Content, DateTime CreatedAt, bool IsPinned);
// Модель из задания. record - компактный неизменяемый тип с готовыми конструктором и свойствами.

record NoteRequest(string? Title, string? Content, bool IsPinned = false);
// Модель входящего запроса (DTO). Отдельная от Note, потому что клиент не должен задавать Id и CreatedAt.
// string? - разрешаем null, чтобы наша валидация сама выдала понятную ошибку, а не падение при биндинге.
