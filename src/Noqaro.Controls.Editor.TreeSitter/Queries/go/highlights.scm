(comment) @comment
[
  (interpreted_string_literal)
  (raw_string_literal)
  (rune_literal)
] @string
[
  (int_literal)
  (float_literal)
] @number
[
  (true)
  (false)
] @boolean
(nil) @constant.builtin

(type_identifier) @type
(field_identifier) @property
(package_identifier) @namespace

(function_declaration name: (identifier) @function)
(method_declaration name: (field_identifier) @function.method)
(call_expression function: (identifier) @function)
(call_expression function: (selector_expression field: (field_identifier) @function.method))

[
  "if"
  "else"
  "switch"
  "case"
  "default"
  "select"
  "for"
  "range"
  "return"
  "break"
  "continue"
  "goto"
  "fallthrough"
  "defer"
  "go"
] @keyword.control

[
  "package"
  "import"
  "func"
  "type"
  "struct"
  "interface"
  "map"
  "chan"
  "var"
  "const"
] @keyword
