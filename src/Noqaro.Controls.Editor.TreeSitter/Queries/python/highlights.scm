(comment) @comment
(string) @string
(escape_sequence) @string.escape
(integer) @number
(float) @float
[
  (true)
  (false)
] @boolean
(none) @constant.builtin

(class_definition name: (identifier) @type)
(function_definition name: (identifier) @function)
(call function: (identifier) @function)
(call function: (attribute attribute: (identifier) @function.method))
(attribute attribute: (identifier) @property)
(decorator) @attribute

[
  "if"
  "elif"
  "else"
  "for"
  "while"
  "return"
  "yield"
  "break"
  "continue"
  "pass"
  "raise"
  "try"
  "except"
  "finally"
  "with"
  "await"
] @keyword.control

[
  "def"
  "class"
  "import"
  "from"
  "as"
  "async"
  "lambda"
  "and"
  "or"
  "not"
  "in"
  "is"
  "global"
  "nonlocal"
  "assert"
  "del"
] @keyword
