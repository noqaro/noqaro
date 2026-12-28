(comment) @comment
[
  (string)
  (template_string)
  (regex)
] @string
(number) @number
[
  (true)
  (false)
] @boolean
[
  (null)
  (undefined)
] @constant.builtin
(this) @variable.builtin
(super) @variable.builtin

(property_identifier) @property
(function_declaration name: (identifier) @function)
(method_definition name: (property_identifier) @function.method)
(class_declaration name: (identifier) @type)
(new_expression constructor: (identifier) @type)
(call_expression function: (identifier) @function)
(call_expression function: (member_expression property: (property_identifier) @function.method))

[
  "if"
  "else"
  "switch"
  "case"
  "default"
  "for"
  "while"
  "do"
  "return"
  "break"
  "continue"
  "throw"
  "try"
  "catch"
  "finally"
  "yield"
  "await"
] @keyword.control

[
  "import"
  "from"
  "export"
  "as"
  "function"
  "class"
  "extends"
  "const"
  "let"
  "var"
  "new"
  "typeof"
  "instanceof"
  "in"
  "of"
  "async"
  "static"
  "get"
  "set"
  "delete"
  "void"
] @keyword
