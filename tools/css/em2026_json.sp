// JSON for the match contract (included by em2026.sp).
//
// JsonFileToKv reads a JSON file into a KeyValues tree, the plugin's way of holding structured
// data: an object becomes a section, an array a section keyed "0", "1", "2"..., a string or a
// number its text, true and false "1" and "0", null an empty string. The writer side is a few
// helpers that escape strings; each file builds its own JSON.

static int s_jsonPos, s_jsonLen;
static char s_jsonError[128];

bool JsonFileToKv(const char[] path, KeyValues kv, char[] error, int errorSize)
{
	int size = FileSize(path);
	if (size <= 0) { strcopy(error, errorSize, "empty or missing file"); return false; }
	File f = OpenFile(path, "rb");
	if (f == null) { strcopy(error, errorSize, "cannot open the file"); return false; }
	char[] text = new char[size + 1];
	int read = f.ReadString(text, size + 1, size);
	delete f;
	if (read < 0) { strcopy(error, errorSize, "cannot read the file"); return false; }
	text[read] = '\0';
	s_jsonPos = 0;
	s_jsonLen = read;
	s_jsonError[0] = '\0';
	// A UTF-8 byte order mark is allowed.
	if (s_jsonLen >= 3 && text[0] == 0xEF && text[1] == 0xBB && text[2] == 0xBF) s_jsonPos = 3;
	JsonSkip(text);
	bool ok = s_jsonPos < s_jsonLen && text[s_jsonPos] == '{' && JsonObjectBody(text, kv);
	if (ok)
	{
		JsonSkip(text);
		if (s_jsonPos < s_jsonLen) { ok = false; JsonFail("text after the end"); }
	}
	else if (s_jsonError[0] == '\0') JsonFail("the file must hold one object");
	kv.Rewind();
	strcopy(error, errorSize, s_jsonError);
	return ok;
}

static void JsonFail(const char[] what)
{
	if (s_jsonError[0] == '\0') FormatEx(s_jsonError, sizeof(s_jsonError), "%s (at byte %d)", what, s_jsonPos);
}

static void JsonSkip(const char[] s)
{
	while (s_jsonPos < s_jsonLen && (s[s_jsonPos] == ' ' || s[s_jsonPos] == '\t' || s[s_jsonPos] == '\n' || s[s_jsonPos] == '\r')) s_jsonPos++;
}

// At '{': the members into the current section.
static bool JsonObjectBody(const char[] s, KeyValues kv)
{
	s_jsonPos++;
	JsonSkip(s);
	if (s_jsonPos < s_jsonLen && s[s_jsonPos] == '}') { s_jsonPos++; return true; }
	char key[128];
	for (;;)
	{
		JsonSkip(s);
		if (s_jsonPos >= s_jsonLen || s[s_jsonPos] != '"') { JsonFail("a key was expected"); return false; }
		if (!JsonString(s, key, sizeof(key))) return false;
		JsonSkip(s);
		if (s_jsonPos >= s_jsonLen || s[s_jsonPos] != ':') { JsonFail("':' was expected"); return false; }
		s_jsonPos++;
		if (!JsonValue(s, kv, key)) return false;
		JsonSkip(s);
		if (s_jsonPos >= s_jsonLen) { JsonFail("the object is not closed"); return false; }
		if (s[s_jsonPos] == ',') { s_jsonPos++; continue; }
		if (s[s_jsonPos] == '}') { s_jsonPos++; return true; }
		JsonFail("',' or '}' was expected");
		return false;
	}
}

// At '[': the elements into the current section, keyed by their index.
static bool JsonArrayBody(const char[] s, KeyValues kv)
{
	s_jsonPos++;
	JsonSkip(s);
	if (s_jsonPos < s_jsonLen && s[s_jsonPos] == ']') { s_jsonPos++; return true; }
	char key[12];
	for (int i = 0; ; i++)
	{
		IntToString(i, key, sizeof(key));
		if (!JsonValue(s, kv, key)) return false;
		JsonSkip(s);
		if (s_jsonPos >= s_jsonLen) { JsonFail("the array is not closed"); return false; }
		if (s[s_jsonPos] == ',') { s_jsonPos++; continue; }
		if (s[s_jsonPos] == ']') { s_jsonPos++; return true; }
		JsonFail("',' or ']' was expected");
		return false;
	}
}

static bool JsonValue(const char[] s, KeyValues kv, const char[] key)
{
	JsonSkip(s);
	if (s_jsonPos >= s_jsonLen) { JsonFail("a value was expected"); return false; }
	int c = s[s_jsonPos];
	if (c == '{' || c == '[')
	{
		kv.JumpToKey(key, true);
		bool ok = c == '{' ? JsonObjectBody(s, kv) : JsonArrayBody(s, kv);
		kv.GoBack();
		return ok;
	}
	char value[1024];
	if (c == '"')
	{
		if (!JsonString(s, value, sizeof(value))) return false;
		kv.SetString(key, value);
		return true;
	}
	int start = s_jsonPos, n = 0;
	while (s_jsonPos < s_jsonLen && s[s_jsonPos] != ',' && s[s_jsonPos] != '}' && s[s_jsonPos] != ']'
		&& s[s_jsonPos] != ' ' && s[s_jsonPos] != '\t' && s[s_jsonPos] != '\n' && s[s_jsonPos] != '\r')
	{
		if (n < sizeof(value) - 1) value[n++] = s[s_jsonPos];
		s_jsonPos++;
	}
	value[n] = '\0';
	if (n == 0) { s_jsonPos = start; JsonFail("a value was expected"); return false; }
	if (StrEqual(value, "true")) kv.SetString(key, "1");
	else if (StrEqual(value, "false")) kv.SetString(key, "0");
	else if (StrEqual(value, "null")) kv.SetString(key, "");
	else if ((value[0] >= '0' && value[0] <= '9') || value[0] == '-') kv.SetString(key, value);
	else { s_jsonPos = start; JsonFail("unknown value"); return false; }
	return true;
}

// At '"': the string, unescaped (\uXXXX as UTF-8).
static bool JsonString(const char[] s, char[] out, int size)
{
	s_jsonPos++;
	int n = 0;
	while (s_jsonPos < s_jsonLen)
	{
		int c = s[s_jsonPos++];
		if (c == '"') { out[n] = '\0'; return true; }
		if (c == '\\')
		{
			if (s_jsonPos >= s_jsonLen) break;
			int e = s[s_jsonPos++];
			switch (e)
			{
				case 'n': c = '\n';
				case 't': c = '\t';
				case 'r': c = '\r';
				case 'b': c = 8;
				case 'f': c = 12;
				case 'u':
				{
					int code = 0;
					for (int k = 0; k < 4 && s_jsonPos < s_jsonLen; k++)
					{
						int h = s[s_jsonPos++];
						code = code * 16 + (h >= 'a' ? h - 'a' + 10 : h >= 'A' ? h - 'A' + 10 : h - '0');
					}
					if (code < 0x80) c = code;
					else if (code < 0x800)
					{
						if (n < size - 2) { out[n++] = 0xC0 | (code >> 6); out[n++] = 0x80 | (code & 0x3F); }
						continue;
					}
					else
					{
						if (n < size - 3) { out[n++] = 0xE0 | (code >> 12); out[n++] = 0x80 | ((code >> 6) & 0x3F); out[n++] = 0x80 | (code & 0x3F); }
						continue;
					}
				}
				default: c = e; // \" \\ \/
			}
		}
		if (n < size - 1) out[n++] = c;
	}
	JsonFail("the string is not closed");
	return false;
}

// ---- writing

// `text` as a JSON string, quotes included.
void JsonQuote(const char[] text, char[] out, int size)
{
	int n = 0;
	if (size < 3) return;
	out[n++] = '"';
	for (int i = 0; text[i] != '\0' && n < size - 3; i++)
	{
		int c = text[i];
		if (c == '"' || c == '\\') { out[n++] = '\\'; out[n++] = c; }
		else if (c == '\n') { out[n++] = '\\'; out[n++] = 'n'; }
		else if (c == '\t') { out[n++] = '\\'; out[n++] = 't'; }
		else if (c >= 0 && c < 32) continue;
		else out[n++] = c;
	}
	out[n++] = '"';
	out[n] = '\0';
}

// Moves `kv` into section `path` ("teams/0/players"); false (and back at the root) if missing.
bool JPath(KeyValues kv, const char[] path)
{
	kv.Rewind();
	char parts[8][32];
	int n = ExplodeString(path, "/", parts, sizeof(parts), sizeof(parts[]));
	for (int i = 0; i < n; i++)
	{
		if (parts[i][0] == '\0') continue;
		if (!kv.JumpToKey(parts[i])) { kv.Rewind(); return false; }
	}
	return true;
}

// The number of elements of the array at `path`.
int JCount(KeyValues kv, const char[] path)
{
	if (!JPath(kv, path)) return 0;
	int n = 0;
	if (kv.GotoFirstSubKey(false))
	{
		do { n++; } while (kv.GotoNextKey(false));
	}
	kv.Rewind();
	return n;
}

// The value at `path`/`key` (path may be empty).
void JGet(KeyValues kv, const char[] path, const char[] key, char[] value, int size, const char[] def = "")
{
	strcopy(value, size, def);
	if (!JPath(kv, path)) return;
	kv.GetString(key, value, size, def);
	kv.Rewind();
}

int JGetInt(KeyValues kv, const char[] path, const char[] key, int def = 0)
{
	char v[32];
	JGet(kv, path, key, v, sizeof(v));
	return v[0] == '\0' ? def : StringToInt(v);
}

float JGetFloat(KeyValues kv, const char[] path, const char[] key, float def = 0.0)
{
	char v[32];
	JGet(kv, path, key, v, sizeof(v));
	return v[0] == '\0' ? def : StringToFloat(v);
}
