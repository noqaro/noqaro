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

(type_identifier) @type
(predefined_type) @type.builtin
(property_identifier) @property

(function_declaration name: (identifier) @function)
(method_definition name: (property_identifier) @function.method)
(class_declaration name: (type_identifier) @type)
(interface_declaration name: (type_identifier) @type)
(type_alias_declaration name: (type_identifier) @type)
(enum_declaration name: (identifier) @type)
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
  "implements"
  "interface"
  "type"
  "enum"
  "namespace"
  "const"
  "let"
  "var"
  "new"
  "typeof"
  "keyof"
  "readonly"
  "public"
  "private"
  "protected"
  "abstract"
  "async"
  "static"
] @keyword
